using System;
using System.Collections.Generic;
using System.IO;
using BaviGeometry.Common;
using BaviGeometry.Native;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// The run: what stops one, the request, and the Last run card with Revert Last Run (the bar's Generate and Apply are
    /// in <c>WeightTransferWindow.Generate.cs</c> since 2.1.0's fourteenth round).
    ///
    /// Only the last run is kept, and Revert Last Run undoes only it. Each renderer goes back to the
    /// mesh it showed before that run, through <see cref="BoneWeightWriter.Revert"/> and its guard
    /// (<see cref="LineageTransferOutput.MayReturnTo"/>): a renderer that shows something else now,
    /// or whose output a newer version was made from, is left alone, and the Console says why. The
    /// written files stay. Until 2.0.90 "Revert All" collected every run of the session but, by that
    /// same guard, could only ever step back one run.
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent LastRunTitle = new GUIContent("Last Run", "What the last run wrote, this editor session.");
        static readonly GUIContent RevertContent = new GUIContent("Revert Last Run",
            "Puts each renderer from the last run back on its previous " +
            "mesh, keeping the written files. Renderers changed afterward " +
            "or with newer mesh versions are skipped (see the Console).");

        /// <summary>The last run: its result, the meshes it wrote, and how many targets it was asked to write.</summary>
        sealed class LastRun
        {
            public WeightTransferResult Result;
            public List<WeightMeshAssetMapping> Mappings = new List<WeightMeshAssetMapping>();
            public int Requested;
        }

        LastRun _lastRun;
        string _notice;
        BaviGui.StatusKind _noticeKind;

        readonly Fold LastRunFold = new Fold("LastRun", true);
        FixedList _runListWidget;
        FixedList RunList => _runListWidget ??= new FixedList(PrefPrefix + "RunListLimit", 5)
        {
            Searchable = false,
            EmptyText = "Nothing was written. The Console says why."
        };

        void SetNotice(string text, BaviGui.StatusKind kind)
        {
            _notice = text;
            _noticeKind = kind;
            _noticeStamp = null;
        }

        void ClearNotice()
        {
            _notice = null;
            _noticeStamp = null;
        }

        // ── What stops a run ──

        string Blocker()
        {
            if (!NativeSolvers.IsAvailable) return "Weight Transfer needs GeometrySolvers.dll, which did not load. " + NativeSolvers.UnavailableReason;
            if (_sourceRenderer == null) return "Pick the source renderer: the body the weights come from.";
            if (_sourceRenderer.sharedMesh == null) return "The source renderer has no mesh.";
            if (_sourceBoneCount == 0) return "The source renderer has no bones.";
            if (IsOpenInMeshEditor(_sourceRenderer)) return "The source is open in the Mesh Editor. Finish that session first.";
            if (_targetRoot == null) return "Pick the target root: its meshes receive the weights.";
            if (_discoveredTargets.Count == 0) return "No skinned mesh under the target root.";
            int ticked = 0;
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null || !t.IsEnabled) continue;
                ticked++;
                if (IsOpenInMeshEditor(t.Renderer)) return $"'{t.Renderer.name}' is open in the Mesh Editor. Finish that session first.";
            }
            if (ticked == 0) return "Tick at least one target mesh.";
            return null;
        }

        string ReadyText()
        {
            int ticked = 0;
            foreach (TargetInfo t in _discoveredTargets) if (t != null && t.Renderer != null && t.IsEnabled) ticked++;
            return $"Ready: {ticked} {(ticked == 1 ? "mesh" : "meshes")} from {_sourceRenderer.name}.";
        }

        WeightTransferRequest BuildRequest(List<WeightTransferTarget> targets)
        {
            // 2.1.0, eleventh round: Active shapes from the scene or the lists, and the source's rows on the targets by name.
            ActiveShapes.Effective(_sourceRenderer, targets.ConvertAll(t => t.Renderer), _heldShapes, _targetActive, _activeFromScene,
                out List<BlendShapeActivation> activeSource, out List<TargetShapeActivation> activeTargets, _shrinkByShape, _shrinkByName);
            var request = new WeightTransferRequest
            {
                ShrinkByName = !_activeFromScene || _shrinkByName,
                SourceRenderer = _sourceRenderer,
                Targets = targets,
                AvatarRoot = _targetRoot,
                OutputFolder = string.IsNullOrEmpty(_outputFolder) ? null : _outputFolder,
                MaskSpec = BuildMaskSpec(),
                // 2.1.0, glove-finger build: Matching ▸ Lock (copied: the run happens after this pass).
                Lock = _lock != null && !_lock.IsEmpty ? _lock.Copy() : null,
                VerboseLogging = _verboseLogging,
                // 2.1.0: Active shapes (copied: the run happens after this pass).
                SourceBlendShapes = activeSource.Count > 0 ? activeSource : null,
                TargetShapesActive = activeTargets.Count > 0 ? activeTargets : null,
            };
            _settings.CopyTo(request);
            return request;
        }

        static string Elapsed(long ms) =>
            ms < 1000 ? $"{ms} ms" : (ms / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

        // ── The Last run card ──

        void DrawLastRunCard()
        {
            LastRun run = _lastRun;
            int written = run.Result != null ? run.Result.Results.Count : 0;
            // 2.1.0, eleventh round (the owner: no counts in headers, "we do not need more clutter"): the title only. A failure is said in a word.
            string summary = written < run.Requested ? "failed" : null;
            bool open = BaviGui.BeginSection(LastRunFold.Open, LastRunTitle, summary, DrawRevertButton, null, summary != null);
            LastRunFold.Open = open;
            if (open)
            {
                List<WeightTransferTargetResult> results = run.Result != null ? run.Result.Results : new List<WeightTransferTargetResult>();
                RunList.Draw(results.Count, null, (r, i) => DrawRunRow(r, results[i]));
            }
            BaviGui.EndSection(open);
        }

        void DrawRevertButton(ref RowCutter row)
        {
            Rect r = BaviGui.Middle(row.Right(Mathf.Min(row.Width * 0.5f, BaviGui.Fit(EditorStyles.miniButton, RevertContent.text, 6f))), LineHeight);
            // Greyed when no renderer shows what the last run wrote any more (a Restore, 2.1.0): there is nothing to revert.
            using (new EditorGUI.DisabledScope(_lastRun == null || !_lastRun.Mappings.Exists(OnShow)))
            {
                var content = new GUIContent(BaviGui.Ellipsize(RevertContent.text, EditorStyles.miniButton, r.width), RevertContent.tooltip);
                if (GUI.Button(r, content, EditorStyles.miniButton)) EditorApplication.delayCall += RevertLastRun;
            }
        }

        void DrawRunRow(Rect r, WeightTransferTargetResult result)
        {
            BaviGui.DrawRowBackground(r, false);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect menu = row.Right(18f);
            string file = string.IsNullOrEmpty(result.AssetPath) ? "in memory" : Path.GetFileNameWithoutExtension(result.AssetPath);
            // The renderer's name leads; the file name is capped at 40 % of the row, as in Advanced Shape Transfer.
            string tip = RunRowTooltip(result);
            float noteWidth = Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, file, 2f), row.Width * 0.4f);
            Rect note = BaviGui.Middle(row.Right(noteWidth), LineHeight);
            string name = result.Renderer != null ? result.Renderer.name : "(missing renderer)";
            // Dimmed when the renderer no longer shows what the run wrote (a Restore, an Undo; 2.1.0): the record stays.
            bool gone = _lastRun != null && result.Renderer != null && !_lastRun.Mappings.Exists(m => m != null && m.Renderer == result.Renderer && OnShow(m))
                        && _lastRun.Mappings.Exists(m => m != null && m.Renderer == result.Renderer);
            if (gone) tip = "No longer shown: the renderer now uses another mesh (after a Restore or an Undo).\n" + tip;
            BaviGui.FittedLabel(BaviGui.Middle(row.Rest, LineHeight), name, gone ? DimRowName : BaviGui.RowNameStyle, tip);
            BaviGui.FittedLabel(note, file, BaviGui.DimMiniRightStyle, tip);
            if (BaviGui.RowMenuButton(menu)) ShowRunMenu(result);
        }

        static GUIStyle _dimRowName;
        static GUIStyle DimRowName => _dimRowName ??= new GUIStyle(BaviGui.RowNameStyle) { normal = { textColor = BaviGui.DimText } };

        static string RunRowTooltip(WeightTransferTargetResult result)
        {
            string where = string.IsNullOrEmpty(result.AssetPath) ? "Kept in memory." : $"Written to {result.AssetPath}.";
            return $"{where}\n{result.MappedBones} source bones mapped, {result.UnmappedBones} with no target bone; " +
                   $"{result.PreservedBoneCount} target bones locked (unmatched).";
        }

        /// <summary>The shared ⋮ of a written mesh (Select in Hierarchy, Show Mesh Asset); Revert Last Run reverts them together.</summary>
        static void ShowRunMenu(WeightTransferTargetResult result) =>
            ObjectRowMenus.ShowWrittenMesh(result.Renderer, result.GeneratedMesh, null);

        void RevertLastRun()
        {
            if (this == null) return;
            LastRun run = _lastRun;
            if (run == null) return;
            int total = 0, back = 0;
            foreach (WeightMeshAssetMapping mapping in run.Mappings)
            {
                if (mapping?.Renderer == null) continue;
                total++;
                BoneWeightWriter.Revert(mapping);
                if (mapping.Renderer.sharedMesh == mapping.OriginalMesh) back++;
            }
            _lastRun = null;
            _applied = null;
            _originalMeshes.Clear();
            _stampNow = StampParts();
            if (back == total)
                SetNotice($"Reverted {back} {(back == 1 ? "mesh" : "meshes")} to what {(back == 1 ? "it" : "they")} showed before the last run. The written files stay.", BaviGui.StatusKind.Done);
            else
                SetNotice($"Reverted {back} of {total} meshes. The Console says why the others were kept.", BaviGui.StatusKind.Warning);
            _bonesDirty = true;
            Repaint();
        }
    }
}
