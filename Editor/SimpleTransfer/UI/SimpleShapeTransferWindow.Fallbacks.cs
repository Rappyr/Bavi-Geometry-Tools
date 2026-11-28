using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// Matching's "No UV partner" box (2.1.0, the refresh; the "Unmatched fallbacks" card before): what happens to target
    /// vertices the UVs found no source for. One row per step, in the order they run, each with its switch,
    /// its distance on the same row ("within" a share of the mesh's size) and how many vertices it answered. And a comparison that builds the match a second
    /// time with other steps, flipped between in the viewer before writing.
    /// </summary>
    public partial class SimpleShapeTransferWindow
    {
        static readonly GUIContent FallbacksTitle = new GUIContent("Match settings",
            "UV radius and fallback steps for target vertices with no source vertex at the same UV. The steps below run top to bottom, each handling vertices left unmatched by the previous step.");

        [SerializeField] bool _fallbacksOpen;

        Correspondence _compareMap;
        MatchCheck _compareCheck;
        MatchSettings _compareSettings;
        string _compareName;
        bool _showingCompare;
        string _compareSummary = "";

        /// <summary>The match the viewer draws: the comparison while it is on show, else the real one.</summary>
        Correspondence ShownMap => _showingCompare && _compareMap != null ? _compareMap : _map;

        const string DistanceWord = "within";
        const string ShareUnit = "%";
        const string PositionReachTip = "Matches source surface points within this distance, as a share of the mesh's size; vertices farther away are left to the next step.";
        const string NearbyReachTip = "How far an offset can propagate to a connected unmatched vertex, as a fraction of the mesh size.";

        static readonly GUIContent LeftUnmatchedContent = new GUIContent("Left unmatched",
            "Vertices no step matched. They do not move in any copied shape.");

        /// <summary>The box, closed at first (Docs/37, rule 9), inside Matching.</summary>
        void DrawFallbacksBox()
        {
            bool none = false;
            SimpleTransferStyle.Depth++;
            _fallbacksOpen = BaviGui.BeginFoldGroup(_fallbacksOpen, FallbacksTitle, ref none, false);
            if (_fallbacksOpen)
            {
                DrawUvRadiusRow();
                if (!_plan.Fallbacks)
                    InfoLine("Runs once both meshes are set.");
                else if (_plan.VertexOrderOnly)
                    InfoLine("Not needed: the vertex order matched every vertex.");
                else
                {
                    StepRow(MatchKind.UvInside, null, null);
                    float reach = _settings.MaxPositionDistance;
                    StepRow(MatchKind.Position, () => _settings.PositionFallback, on => _settings.PositionFallback = on,
                        PositionReachTip, ref reach, 0.0001f, 1f);
                    if (!Mathf.Approximately(reach, _settings.MaxPositionDistance)) { _settings.MaxPositionDistance = reach; SavePrefs(); RequestRematch(); }
                    StepRow(MatchKind.Filled, () => _settings.FillFromNeighbours, on => _settings.FillFromNeighbours = on);
                    float nearby = _settings.NearbyReach;
                    StepRow(MatchKind.FilledNearby, () => _settings.FillFromNearby, on => _settings.FillFromNearby = on,
                        NearbyReachTip, ref nearby, 0.001f, 2f);
                    if (!Mathf.Approximately(nearby, _settings.NearbyReach)) { _settings.NearbyReach = nearby; SavePrefs(); RequestRematch(); }
                    StepRow(MatchKind.Unmatched, null, null);
                }
            }
            SimpleTransferStyle.Depth--;
            BaviGui.EndGroup();
        }

        /// <summary>One line in place of what is not there (Docs/37, rule 15).</summary>
        static void InfoLine(string text)
        {
            BaviGui.EndRows();
            Rect r = GUILayoutUtility.GetRect(0f, BaviGui.RowHeight, GUILayout.ExpandWidth(true));
            BaviGui.FittedLabel(BaviGui.Middle(r, BaviGui.LineHeight), text, BaviGui.DimLabelStyle);
        }

        void StepRow(MatchKind kind, System.Func<bool> get, System.Action<bool> set)
        {
            float unused = 0f;
            StepRow(kind, get, set, null, ref unused, 0f, 0f);
        }

        /// <summary>
        /// One step as a settings row: its name in the label column (2.1.0: no colour of its own; the viewer draws only
        /// matched, filled in and unmatched), its switch, its distance with "within" and "%" when it has one (greyed while off), how many vertices it
        /// answered at the right in grey, and its ⋮. A step that always runs, and the last row, have no switch.
        /// </summary>
        void StepRow(MatchKind kind, System.Func<bool> get, System.Action<bool> set, string reachTip, ref float reach, float min, float max)
        {
            int count = _check.Count(kind);
            Rect r = BaviGui.RowRect();
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect menu = row.Right(18f);
            row.Right(2f);
            string counted = count.ToString("N0");
            Rect number = row.Right(BaviGui.Fit(BaviGui.DimMiniRightStyle, counted, 4f));
            Rect name = row.Left(Mathf.Max(24f, BaviGui.LabelInBox(EditorGUIUtility.labelWidth) - BaviGui.Gap));
            string label = kind == MatchKind.Unmatched ? LeftUnmatchedContent.text : MatchColors.Label(kind);
            string tip = (kind == MatchKind.Unmatched ? LeftUnmatchedContent.tooltip : MatchColors.Explain(kind));
            BaviGui.FittedLabel(BaviGui.Middle(name, BaviGui.LineHeight), label, BaviGui.RowNameStyle, tip);

            bool on = get == null || get();
            if (set != null)
            {
                bool now = BaviGui.Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), on,
                    "Run this step, or leave its vertices to the next one.");
                if (now != on) { TurnStep(set, now); on = now; }
            }
            if (reachTip != null)
            {
                row.Left(6f);
                using (new EditorGUI.DisabledScope(!on))
                {
                    SettingRows.Word(ref row, DistanceWord, reachTip);
                    row.Left(4f);
                    Rect field = BaviGui.Middle(row.Left(BaviGui.NumberFieldWidth), BaviGui.LineHeight);
                    float percent = BaviGui.NumberField(field, reach * 100f, reachTip);
                    SettingRows.Word(ref row, ShareUnit);
                    reach = Mathf.Clamp(percent / 100f, min, max);
                }
            }
            GUI.Label(BaviGui.Middle(number, BaviGui.LineHeight),
                new GUIContent(counted, $"{counted} vertices, {MatchCheck.Percent(count / (float)Mathf.Max(1, _check.TargetVertexCount))} of the target"),
                BaviGui.DimMiniRightStyle);
            if (BaviGui.RowMenuButton(menu)) ShowStepMenu(kind, count, get, set);
        }

        /// <summary>A step's ⋮: frame its vertices, turn it, and compare the match with other steps.</summary>
        void ShowStepMenu(MatchKind kind, int count, System.Func<bool> get, System.Action<bool> set)
        {
            var m = new GenericMenu();
            if (count > 0) m.AddItem(new GUIContent("Focus on the Next Piece With These"), false, () => ShowNextOfKind(kind));
            else m.AddDisabledItem(new GUIContent("Focus on the Next Piece With These"));
            m.AddSeparator("");
            if (set != null)
            {
                bool on = get();
                m.AddItem(new GUIContent(on ? "Turn This Step Off" : "Turn This Step On"), false, () => TurnStep(set, !on));
                m.AddItem(new GUIContent("Compare/With This Step " + (on ? "Off" : "On")), false, () => CompareWith(kind, !on));
            }
            AddCompareItems(m, "Compare/");
            m.ShowAsContext();
        }

        void TurnStep(System.Action<bool> set, bool on)
        {
            set(on);
            SavePrefs();
            RequestRematch();
        }

        /// <summary>Frames the next target piece holding a vertex of one of these kinds.</summary>
        void ShowNextOfKind(params MatchKind[] kinds)
        {
            if (_map == null || _viewer == null || _targetMatch == null) return;
            int count = _targetMatch.PieceCount;
            for (int step = 1; step <= count; step++)
            {
                int p = (_fallbackIndex + step + count) % count;
                bool any = false;
                foreach (int t in _targetMatch.PieceVertices[p])
                {
                    foreach (var kind in kinds) if (_map.Kind[t] == kind) { any = true; break; }
                    if (any) break;
                }
                if (!any) continue;
                _fallbackIndex = p;
                _viewer.Focus(p);
                SetFocusText(p);
                return;
            }
            _focusText = "No piece has any.";
        }

        int _fallbackIndex = -1;

        // ── Comparing two settings ────────────────────────────────────────────

        /// <summary>The comparisons every step's ⋮ offers, and Stop Comparing.</summary>
        void AddCompareItems(GenericMenu menu, string prefix)
        {
            void Item(string text, MatchSettings other, string name)
            {
                menu.AddItem(new GUIContent(prefix + text), _compareName == name, () => BuildComparison(other, name));
            }
            var none = _settings.Clone();
            none.PositionFallback = false;
            none.FillFromNeighbours = false;
            none.FillFromNearby = false;
            Item("With No Step On", none, "no step on");

            var all = _settings.Clone();
            all.PositionFallback = true;
            all.FillFromNeighbours = true;
            all.FillFromNearby = true;
            Item("With Every Step On", all, "every step on");

            menu.AddSeparator(prefix);
            if (_compareMap == null) menu.AddDisabledItem(new GUIContent(prefix + "Stop Comparing"));
            else menu.AddItem(new GUIContent(prefix + "Stop Comparing"), false, StopComparing);
        }

        void CompareWith(MatchKind kind, bool on)
        {
            var other = _settings.Clone();
            string name;
            switch (kind)
            {
                case MatchKind.Position: other.PositionFallback = on; name = (on ? "with" : "without") + " " + MatchColors.Label(MatchKind.Position); break;
                case MatchKind.Filled: other.FillFromNeighbours = on; name = (on ? "with" : "without") + " " + MatchColors.Label(MatchKind.Filled); break;
                case MatchKind.FilledNearby: other.FillFromNearby = on; name = (on ? "with" : "without") + " " + MatchColors.Label(MatchKind.FilledNearby); break;
                default: return;
            }
            BuildComparison(other, name);
        }

        void BuildComparison(MatchSettings other, string name)
        {
            if (_builder == null || _map == null) return;
            try
            {
                _compareSettings = other;
                _compareMap = _builder.Build(other, _decisions);
                _compareCheck = MatchCheck.From(_sourceMatch, _targetMatch, _compareMap);
                _compareName = name;
                _compareSummary = MeasureDifference(_map, _compareMap);
            }
            catch (System.Exception e)
            {
                StopComparing();
                SetNotice("The comparison failed: " + e.Message, true);
                Debug.LogException(e);
            }
            Repaint();
        }

        /// <summary>Takes the compared settings as your own and stops comparing.</summary>
        void AdoptComparedSettings()
        {
            var adopt = _compareSettings;
            if (adopt == null) return;
            StopComparing();
            _settings.PositionFallback = adopt.PositionFallback;
            _settings.FillFromNeighbours = adopt.FillFromNeighbours;
            _settings.FillFromNearby = adopt.FillFromNearby;
            SavePrefs();
            RequestRematch();
        }

        void StopComparing()
        {
            _compareMap = null;
            _compareCheck = null;
            _compareSettings = null;
            _compareName = null;
            _compareSummary = "";
            ShowComparison(false);
        }

        void ShowComparison(bool show)
        {
            _showingCompare = show && _compareMap != null;
            _viewer?.SetMatch(ShownMap, _showingCompare ? _compareCheck : _check, _decisions);
            _viewer?.InvalidateShape();
            Repaint();
        }

        /// <summary>
        /// How far apart the two settings put the same vertices, measured on the shape on show (or
        /// on the basis difference when no shape is chosen), in mesh units.
        /// </summary>
        string MeasureDifference(Correspondence a, Correspondence b)
        {
            if (_sourceMatch == null || _targetMatch == null) return "";
            Vector3[] source = null;
            int shape = PreviewShapeIndex();
            string what = "the basis difference";
            if (shape >= 0 && _source.Mesh != null)
            {
                source = FrameBlend.At(_source.Mesh, shape, 100f);
                what = "shape \"" + _previewShapeName + "\"";
            }

            Vector3[] Values(Correspondence map)
            {
                if (source == null) return ShapeDeltaMapper.BasisDifference(map, _sourceMatch, _targetMatch);
                var result = new Vector3[_targetMatch.VertexCount];
                ShapeDeltaMapper.Map(map, _sourceMatch, source, null, null, Quaternion.identity, 1f, result, null, null);
                return result;
            }

            var first = Values(a);
            var second = Values(b);
            var differences = new List<float>();
            for (int t = 0; t < first.Length; t++)
                if (a.IsCovered(t) || b.IsCovered(t)) differences.Add((first[t] - second[t]).magnitude);
            if (differences.Count == 0) return $"Neither gives any vertex a value on {what}.";
            differences.Sort();
            float median = differences[differences.Count / 2];
            float p90 = differences[Mathf.Min(differences.Count - 1, (int)(differences.Count * 0.9f))];
            float worst = differences[differences.Count - 1];
            if (worst <= _targetMatch.Size * 1e-6f) return $"Both give exactly the same result on {what}.";
            return $"On {what}, where either gives a value: median {FormatLength(median)}, " +
                   $"90% within {FormatLength(p90)}, worst {FormatLength(worst)}.";
        }

    }
}
