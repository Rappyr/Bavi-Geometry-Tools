using System.Collections.Generic;
using System.Diagnostics;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// GENERATE, COMPARE, APPLY (2.0.108; the owner: "a simplified streamlined approach that allows us to compare two
    /// results and then choose the best one to apply"; critics' synthesis approved 2026-11-06).
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Generate computes every ticked shape on every ticked target mesh, in memory (<see cref="ShapeTransferService.Preview"/>); nothing is written | The viewer shows what Apply will write, for every shape |
    /// | A finished Generate becomes Generated; the one before becomes Previous. A cancelled run, or one that made nothing, keeps both as they were | A good result is never lost to a cancel |
    /// | Apply writes Generated as it is (<see cref="ShapeTransferService.WriteGenerated"/>), nothing computed again, and only while the window's stamp equals Generated's | What is on show and what is written can never differ ("are we applying the pinned result or the last generated result?") |
    /// | Use These Settings swaps Previous and Generated and puts Previous's settings, mask and ticks back in the window | The better of the two is chosen without a second wait |
    /// | Copy to Component copies what made Generated into a group (<see cref="CopyToComponentWindow"/>) | The non-destructive way: the group runs at upload |
    /// </summary>
    public partial class ShapeTransferWindow
    {
        /// <summary>One Generate: what it was made with (its stamp, settings, mask, ticks) and each target's shapes.</summary>
        sealed class Generation
        {
            public string Stamp;
            public string SourceKey;
            public ShapeTransferSettings Settings;
            public string MaskName;
            public bool MaskInvert, MaskSkip;
            public HeldShape[] Held = new HeldShape[0];   // 2.1.0: the source's active shapes it was made with
            public TargetActiveShape[] TargetActive = new TargetActiveShape[0];   // 2.1.0: and the targets'
            public bool FromScene;   // 2.1.0, eleventh round: Active shapes from the scene
            public bool ShrinkByName, ShrinkByShape;   // 2026-11-24: Auto's Shrink keys ▸ Name, Shape
            public readonly HashSet<string> Shapes = new HashSet<string>();
            public readonly HashSet<string> Inverted = new HashSet<string>();   // the shapes whose inverted shape it made (Transfer Inverted)
            public readonly List<SkinnedMeshRenderer> Targets = new List<SkinnedMeshRenderer>();
            public readonly List<TargetPreview> Previews = new List<TargetPreview>();
            public readonly Dictionary<SkinnedMeshRenderer, TargetPreview> ByTarget = new Dictionary<SkinnedMeshRenderer, TargetPreview>();
            public readonly List<string> Failures = new List<string>();
            // How many meshes each shape makes clip at weight 100 (by the Clipping Without the Shape switch), as the viewer checked them.
            public readonly Dictionary<string, int> ClippingMeshes = new Dictionary<string, int>();
            public System.DateTime At;
            public double Ms;
            public System.DateTime AppliedAt;
            /// <summary>What its Apply wrote: "Applied" holds only while every renderer shows it (2.1.0, Docs/46).</summary>
            public readonly List<MeshAssetMapping> Written = new List<MeshAssetMapping>();
            public string MaskWords => string.IsNullOrEmpty(MaskName) ? "none" : MaskName + (MaskInvert ? " (inverted)" : "") + (MaskSkip ? ", skipping meshes without it" : "");
            public int MeshesWithShapes
            {
                get
                {
                    int n = 0;
                    foreach (TargetPreview p in Previews) if (p.Shapes.Count > 0) n++;
                    return n;
                }
            }
        }

        Generation _generated, _previous;
        // The generation an Apply wrote and the meshes still show (a review: a flag on each generation stayed set after a
        // Revert, and came back with Use These Settings). Cleared by every revert.
        Generation _applied;
        bool _generateRequested, _applyRequested, _copyRequested;

        static readonly GUIContent GenerateContent = new GUIContent("Generate",
            "Computes all ticked shapes on ticked target meshes in memory without saving files. The " +
            "viewer displays the result as Generated and keeps the previous generation as Previous.");
        static readonly GUIContent ApplyContent = new GUIContent("Apply",
            "Saves the current generated result as new mesh versions without recomputing. You can revert these changes from Last Run.");
        static readonly GUIContent CopyToComponentContent = new GUIContent("Copy to Component…",
            "Copy the source mesh, the ticked shapes and meshes, the mask and every setting into a group of the avatar's Shape Transfer " +
            "component. The group runs at upload; nothing is written now. A review opens first.");
        static readonly GUIContent UseSettingsContent = new GUIContent("Use These Settings",
            "Swaps Previous with Generated and brings back Previous's settings, " +
            "mask, and ticks without recomputing, so Apply can write it at once.");

        // ── The stamp: everything a generation depends on ──

        /// <summary>
        /// The source mesh as the viewer and a generation see it: the renderer, its mesh, the space, the weld and (2.1.0) the
        /// held shapes.
        /// </summary>
        string SourceKey()
        {
            string body = BodyKey();
            return body == "none" ? body : body + "|" + HeldKey();
        }

        /// <summary>
        /// The source without its active shapes: the mesh, its import, the space and the weld. The viewer rebuilds its body
        /// and its meshes from scratch only when this changes (2.1.0: an active weight only moves them).
        /// </summary>
        string BodyKey()
        {
            if (_sourceRenderer == null || _sourceRenderer.sharedMesh == null) return "none";
            return $"{_sourceRenderer.GetInstanceID()}|{MeshStamp(_sourceRenderer.sharedMesh)}|{ImportStamp(_sourceRenderer.sharedMesh)}|{vertexTransformMode}|{MatrixStamp(_sourceRenderer)}|{ViewWeld}";
        }

        static HeldShape[] CopyHeld(HeldShape[] from)
        {
            if (from == null) return new HeldShape[0];
            var copy = new List<HeldShape>();
            foreach (HeldShape h in from) if (h != null) copy.Add(new HeldShape(h.name, h.weight));
            return copy.ToArray();
        }

        // The mesh before the Shape Transfers on it, per renderer and the mesh it shows (resolved once: it reads the lineage).
        readonly Dictionary<string, Mesh> _startMeshes = new Dictionary<string, Mesh>();

        /// <summary>
        /// A target's key: the mesh before the Shape Transfers on it (<see cref="BlendShapeWriter.MeshBeforeTransfers"/>) and
        /// its place in the window's Positions mode. That mesh has the vertices, the bone weights and the own shapes a
        /// generation depends on, and an Apply does not change it, so applying does not make the generation out of date.
        /// </summary>
        string StartKey(SkinnedMeshRenderer renderer)
        {
            Mesh shown = renderer.sharedMesh;
            string key = renderer.GetInstanceID() + "|" + MeshStamp(shown);
            if (!_startMeshes.TryGetValue(key, out Mesh start))
            {
                start = (shown != null ? BlendShapeWriter.MeshBeforeTransfers(shown, renderer, quiet: true) : null) ?? shown;
                _startMeshes[key] = start;
            }
            return MeshStamp(start) + "|" + ImportStamp(start) + "|" + MatrixStamp(renderer);
        }

        /// <summary>
        /// The mesh a renderer's mesh was before the Shape Transfers on it (what it shows when no transfer added to it): its
        /// shapes are the mesh's own. A run does not start from it: Apply writes onto the mesh the renderer shows (the
        /// owner, 2026-11-20: transfers compound).
        /// </summary>
        Mesh StartMeshOf(SkinnedMeshRenderer renderer)
        {
            StartKey(renderer);
            Mesh shown = renderer.sharedMesh;
            return _startMeshes.TryGetValue(renderer.GetInstanceID() + "|" + MeshStamp(shown), out Mesh start) ? start : shown;
        }

        /// <summary>A mesh asset's import (a reimport with the same counts changes it; a review found the stamp missed it).</summary>
        static string ImportStamp(Mesh mesh)
        {
            string path = mesh != null ? AssetDatabase.GetAssetPath(mesh) : null;
            return string.IsNullOrEmpty(path) ? "" : AssetDatabase.GetAssetDependencyHash(path).ToString();
        }

        /// <summary>The window's stamp now: the settings, the mask and its files, the source, the ticked shapes and each ticked target's key.</summary>
        string GenerationStamp()
        {
            var keys = new List<string>();
            // A held shape is not made (a review: ticking or unticking one changed the stamp, and Apply refused a current result).
            foreach (string name in _shapeNames) if (_tickedShapes.Contains(name) && !IsHeld(name)) keys.Add("shape=" + name);
            foreach (string name in _shapeNames) if (IsInverted(name)) keys.Add("inverted=" + name + "@" + InvertedWeight(name));
            foreach (TargetInfo t in EnabledTargets())
                keys.Add(t.Renderer.GetInstanceID() + ":" + StartKey(t.Renderer) + (string.IsNullOrEmpty(maskName) ? "" : ":" + MaskFileStamp(t.Renderer)));
            return PreviewStampOf(Settings(), SourceKey(), maskName, maskInvert, maskSkipMissing, false, keys);
        }

        /// <summary>What changed since a generation, in the window's words (empty when its stamp still matches).</summary>
        List<string> ChangesSince(Generation gen)
        {
            var changes = SettingDifferences(gen.Settings, Settings(), gen.MaskWords, MaskWords());
            if (gen.SourceKey != SourceKey()) changes.Add("the source mesh or the active shapes");
            var ticked = new HashSet<string>();
            foreach (string name in _shapeNames)
                if (IsInverted(name)) ticked.Add(name + InvertedSuffix);   // Generated holds what it wrote
                else if (_tickedShapes.Contains(name)) ticked.Add(name);
            if (gen.Held != null) foreach (HeldShape h in gen.Held) ticked.Remove(h.name);   // held: never in Generated
            if (!ticked.SetEquals(gen.Shapes)) changes.Add("the ticked shapes");
            var targets = new HashSet<SkinnedMeshRenderer>();
            foreach (TargetInfo t in EnabledTargets()) targets.Add(t.Renderer);
            if (!targets.SetEquals(gen.Targets)) changes.Add("the ticked meshes");
            if (changes.Count == 0 && GenerationStamp() != gen.Stamp) changes.Add("a target mesh, its place or its mask file");
            return changes;
        }

        bool IsCurrent(Generation gen) => gen != null && gen.Stamp == GenerationStamp();

        // ── Generate ──

        void Generate()
        {
            EndTextEdit();
            _startMeshes.Clear();
            RefreshBlendShapes();
            RefreshTargets();
            string blocker = Blocker();
            if (blocker != null)
            {
                _notice = blocker;
                _noticeKind = BaviGui.StatusKind.Warning;
                return;
            }
            // A mesh with Read/Write off cannot be read: Generate turns it on, as a transfer does, once asked.
            var unreadable = new List<Mesh>();
            foreach (TargetInfo t in EnabledTargets())
                if (t.Renderer.sharedMesh != null && !t.Renderer.sharedMesh.isReadable && !unreadable.Contains(t.Renderer.sharedMesh))
                    unreadable.Add(t.Renderer.sharedMesh);
            if (unreadable.Count > 0)
            {
                var names = new List<string>();
                foreach (Mesh m in unreadable) names.Add(m.name);
                if (!EditorUtility.DisplayDialog("Advanced Shape Transfer",
                        $"{unreadable.Count} target {(unreadable.Count == 1 ? "mesh has" : "meshes have")} Read/Write off ({string.Join(", ", names)}). " +
                        "Generate turns it on: the import settings change and the meshes are imported again. Go on?", "Turn It On", "Cancel"))
                    return;
                foreach (Mesh m in unreadable) MeshReadWrite.TryEnable(m);
                RefreshTargets();
            }

            List<TargetInfo> targets = EnabledTargets();
            BlendShapeData[] sourceShapes = MeshDataExtractor.ExtractBlendShapes(_sourceRenderer.sharedMesh);
            var selected = new List<int>();
            for (int i = 0; i < sourceShapes.Length; i++)
                if (sourceShapes[i] != null && _tickedShapes.Contains(sourceShapes[i].Name)) selected.Add(i);
            var maskMeshes = new Dictionary<SkinnedMeshRenderer, Mesh>();
            foreach (TargetInfo t in targets) maskMeshes[t.Renderer] = t.Renderer.sharedMesh;
            var request = new TransferRequest
            {
                ShrinkByName = DropShrinkByName,
                SourceRenderer = _sourceRenderer,
                Targets = targets,
                SourceBlendShapes = sourceShapes,
                SelectedShapeIndices = selected,
                SourceShapesHeld = HeldForRequest(),
                TargetShapesActive = TargetsForRequest(),
                InvertedShapes = InvertedForRequest(),
                MaskSpec = string.IsNullOrEmpty(maskName) ? null : new TransferMaskSpec
                {
                    MaskName = maskName,
                    Invert = maskInvert,
                    SkipTargetsMissingMask = maskSkipMissing,
                },
                MaskMeshOverrides = maskMeshes,
            };
            ShapeTransferSettings settings = Settings();
            settings.ApplyTo(request);
            string stamp = GenerationStamp();

            var watch = Stopwatch.StartNew();
            request.Progress = (target, done) =>
                EditorUtility.DisplayCancelableProgressBar("Advanced Shape Transfer", $"Generating on {target} (nothing is written)…", done);
            TransferResult result;
            try
            {
                result = ShapeTransferService.Preview(request);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (result.Cancelled)
            {
                _notice = "Stopped: nothing kept" + (_generated != null ? "; The last generated result is kept." : ".");
                _noticeKind = BaviGui.StatusKind.Warning;
                return;
            }
            bool any = false;
            foreach (TargetPreview p in result.Previews) any |= p.Shapes.Count > 0 || p.Kept || p.KeptShapes.Count > 0;
            if (!any)
            {
                _notice = "Nothing was generated" + (result.Failures.Count > 0 ? ": " + string.Join(" ", result.Failures) : " (every shape was empty).") +
                          (_generated != null ? " The last generated result is kept." : "");
                _noticeKind = BaviGui.StatusKind.Error;
                return;
            }
            var gen = new Generation
            {
                Stamp = stamp, SourceKey = SourceKey(), Settings = settings, MaskName = maskName, MaskInvert = maskInvert, MaskSkip = maskSkipMissing,
                Held = CopyHeld(heldShapes), TargetActive = CopyTargetActive(targetActiveShapes), FromScene = activeFromScene, ShrinkByName = shrinkByName, ShrinkByShape = shrinkByShape, At = System.DateTime.Now, Ms = watch.Elapsed.TotalMilliseconds,
            };
            // A held shape is not transferred (HeldShapes): Generated lists only what it made.
            var heldNames = new HashSet<string>();
            foreach (HeldShape h in gen.Held) heldNames.Add(h.name);
            foreach (int i in selected)
            {
                string name = sourceShapes[i].Name;
                if (!IsInverted(name) && !heldNames.Contains(name)) gen.Shapes.Add(name);
            }
            // Written inverted: asked for (gen.Inverted, restored by Use These Settings) or active (the run's own).
            foreach (string name in _shapeNames)
                if (IsInverted(name))
                {
                    gen.Shapes.Add(name + InvertedSuffix);
                    if (IsInvertedExplicit(name)) gen.Inverted.Add(name);
                }
            foreach (TargetInfo t in targets) gen.Targets.Add(t.Renderer);
            foreach (TargetPreview p in result.Previews)
            {
                gen.Previews.Add(p);
                gen.ByTarget[p.Renderer] = p;
            }
            gen.Failures.AddRange(result.Failures);
            _previous = _generated;
            _generated = gen;
            _viewTargets = 0;
            _viewDirty = true;
            ClearNotice();
        }

        // ── Apply ──

        void Apply()
        {
            Generation gen = _generated;
            if (gen == null) return;
            EndTextEdit();
            _startMeshes.Clear();
            RefreshBlendShapes();
            RefreshTargets();
            if (!IsCurrent(gen))
            {
                _notice = "Not applied: changed since Generate (" + string.Join(", ", ChangesSince(gen)) + "). Generate again.";
                _noticeKind = BaviGui.StatusKind.Warning;
                return;
            }
            // Each new version is made from the mesh its renderer shows (the owner, 2026-11-20: transfers compound). Until
            // then every target first went back to the mesh before the Shape Transfers on it, so a second run with other
            // shapes (the breast shapes, then the hip shapes) left only the second run's shapes on the mesh.
            var request = new TransferRequest
            {
                ShrinkByName = DropShrinkByName,
                SourceRenderer = _sourceRenderer,
                Targets = EnabledTargets(),
                OutputFolder = string.IsNullOrEmpty(outputFolder) ? null : outputFolder,
            };
            gen.Settings.ApplyTo(request);
            TransferResult result = ShapeTransferService.WriteGenerated(request, gen.Previews);
            if (result.Results.Count > 0)
            {
                _applied = gen;
                gen.AppliedAt = System.DateTime.Now;
                gen.Written.Clear();
                gen.Written.AddRange(result.AssetMappings);
            }
            ReportWrite(result);
            _viewDirty = true;
        }

        // ── Use These Settings ──

        /// <summary>Previous becomes Generated: the two swap, and the window takes Previous's settings, mask and ticks.</summary>
        void UsePrevious()
        {
            if (_previous == null) return;
            EndTextEdit();
            // No Undo step: the window's state (the two generations, the ticks) cannot all be undone, and the button does it again.
            (_generated, _previous) = (_previous, _generated);
            Generation gen = _generated;
            SetSettings(gen.Settings);
            heldShapes = CopyHeld(gen.Held);
            targetActiveShapes = CopyTargetActive(gen.TargetActive);
            activeFromScene = gen.FromScene;
            shrinkByName = gen.ShrinkByName;
            shrinkByShape = gen.ShrinkByShape;
            maskName = gen.MaskName ?? "";
            maskInvert = gen.MaskInvert;
            maskSkipMissing = gen.MaskSkip;
            _tickedShapes.Clear();
            _invertedShapes.Clear();
            foreach (string name in gen.Shapes)
            {
                string origin = name.EndsWith(InvertedSuffix) ? name.Substring(0, name.Length - InvertedSuffix.Length) : null;
                // An inverted shape: its own shape ticked (asked for, or active), unless the source has a shape of that name.
                if (origin != null && System.Array.IndexOf(_shapeNames, name) < 0) _tickedShapes.Add(origin);
                else _tickedShapes.Add(name);
            }
            _invertedShapes.UnionWith(gen.Inverted);
            foreach (TargetInfo t in _discoveredTargets) if (t != null && t.Renderer != null) t.IsEnabled = gen.Targets.Contains(t.Renderer);
            _shapesOnTargets = null;
            So.Update();
            _viewTargets = 0;
            _viewDirty = true;
            ClearNotice();
        }

        /// <summary>The window's settings from <paramref name="s"/> (the inverse of <see cref="Settings"/>).</summary>
        void SetSettings(ShapeTransferSettings s)
        {
            transferMethod = s.Method;
            vertexTransformMode = s.TransformMode;
            visibilityFiltering = s.VisibilityFiltering;
            anchorDistance = s.AnchorDistance;
            anchorAutoMultiplier = s.AnchorAutoMultiplier;
            weldVertices = s.WeldVertices;
            weldDistance = s.WeldDistance;
            outfitAsOneMesh = s.OutfitAsOneMesh;
            nNeighbors = s.NNeighbors;
            tCoef = s.TCoef;
            stripEmptyShapes = s.StripEmptyShapes;
            emptyThreshold = s.EmptyThreshold;
            smoothIterations = s.SmoothIterations;
            smoothStrength = s.SmoothStrength;
            distanceSmoothEnabled = s.DistanceSmoothEnabled;
            distanceSmoothRadius = s.DistanceSmoothRadius;
            distanceSmoothFalloff = s.DistanceSmoothFalloff;
            distanceSmoothIterations = s.DistanceSmoothIterations;
            distanceSmoothStart = s.DistanceSmoothStart;
            legsSpread = s.LegsSpread;
            legSpreadDegrees = s.LegSpreadDegrees;
            distanceAttenuationRadius = s.DistanceAttenuationRadius;
            distanceAttenuationFalloff = s.DistanceAttenuationFalloff;
            centerSmoothAxis = s.CenterSmoothAxis;
            centerSmoothFalloff = s.CenterSmoothFalloff;
            sourceClampFactor = s.SourceClampFactor;
            recalculateNormals = s.RecalculateNormals;
            correctPenetration = s.CorrectPenetration;
            penetrationClearance = s.PenetrationClearance;
            penetrationMode = s.PenetrationMode;
            weightAwareMatching = s.WeightAwareMatching;
            weightMatchThreshold = s.WeightMatchThreshold;
            weightMatchForeignPenalty = s.WeightMatchForeignPenalty;
            weightMatchPenalizedBones = s.WeightMatchPenalizedBones ?? "";
            overrideExistingBlendshapes = s.OverrideExisting;
        }

        /// <summary>Ends a number being typed, so it cannot be written back over what a button just set (a review).</summary>
        static void EndTextEdit()
        {
            GUI.FocusControl(null);
            EditorGUIUtility.editingTextField = false;
        }

        // ── The bar at the foot ──

        // The stamp a notice was shown at: once anything the stamp holds changes, the notice gives way to the status (a
        // review: an old notice hid why Apply was greyed).
        string _noticeStamp;

        void DrawGenerateBar(Rect r)
        {
            string blocker = Blocker();
            string stampNow = GenerationStamp();
            if (!string.IsNullOrEmpty(_notice))
            {
                if (_noticeStamp == null) _noticeStamp = stampNow;
                else if (_noticeStamp != stampNow) ClearNotice();
            }
            bool current = _generated != null && _generated.Stamp == stampNow;
            string text;
            BaviGui.StatusKind kind = BaviGui.StatusKind.Waiting;
            if (!string.IsNullOrEmpty(_notice)) { text = Fitting(r.width, _notice, ShortNotice(_notice)); kind = _noticeKind; }
            else if (blocker != null) text = blocker;
            else if (_generated == null)
            {
                int shapes = TransferredShapeCount(), meshes = EnabledTargets().Count;
                string makes = $"Generate makes {shapes} {(shapes == 1 ? "shape" : "shapes")} on {meshes} {(meshes == 1 ? "mesh" : "meshes")}";
                text = Fitting(r.width, makes + ". Nothing is written.", makes + ".", $"{shapes} {(shapes == 1 ? "shape" : "shapes")} · {meshes} {(meshes == 1 ? "mesh" : "meshes")}");
            }
            else if (!current)
            {
                text = "Changed since Generate: " + string.Join(", ", ChangesSince(_generated)) + ". Generate again before Apply.";
                kind = BaviGui.StatusKind.Warning;
            }
            else if (AppliedOnShow())
            {
                text = Fitting(r.width, $"Applied at {_generated.AppliedAt:HH:mm}. Last Run can revert it.", $"Applied at {_generated.AppliedAt:HH:mm}.");
                kind = BaviGui.StatusKind.Done;
            }
            else
            {
                int shapes = _generated.Shapes.Count, meshes = _generated.MeshesWithShapes;
                // The short forms for a narrow window (2.1.0: Restore… takes room at the left).
                text = Fitting(r.width,
                    $"Generated at {_generated.At:HH:mm} in {Duration(_generated.Ms)}. Apply writes {shapes} {(shapes == 1 ? "shape" : "shapes")} on {meshes} {(meshes == 1 ? "mesh" : "meshes")}.",
                    $"Generated {_generated.At:HH:mm} · {meshes} {(meshes == 1 ? "mesh" : "meshes")}",
                    $"Generated {_generated.At:HH:mm}");
                if (_generated.Failures.Count > 0)
                {
                    text += $" {_generated.Failures.Count} failed: " + string.Join(" ", _generated.Failures);
                    kind = BaviGui.StatusKind.Warning;
                }
            }
            // While Previous is on show, the bar says which result Apply writes (the owner: "are we applying the pinned
            // result or the last generated result?").
            if (string.IsNullOrEmpty(_notice) && blocker == null && current && ViewerShown && _viewTargets == 1 && _previous != null)
            {
                text = "Showing Previous. Apply writes Generated; Use These Settings makes Previous the one Apply writes.";
                kind = BaviGui.StatusKind.Waiting;
            }
            bool canApply = blocker == null && current && !AppliedOnShow() && _generated.MeshesWithShapes > 0;
            string restoreBlocker = RestoreBlocker();
            int clicked = BaviGui.RunBar(r, RestoreButton(restoreBlocker), restoreBlocker == null, new[] { CopyToComponentContent, GenerateContent, ApplyContent },
                new[] { blocker == null, blocker == null, canApply }, canApply ? 2 : 1, text, kind, out bool restore);
            if (clicked == 0) _copyRequested = true;
            else if (clicked == 1) _generateRequested = true;
            else if (clicked == 2) _applyRequested = true;
            if (restore) EditorApplication.delayCall += OpenRestore;
        }

        static GUIContent[] BarButtons => new[] { CopyToComponentContent, GenerateContent, ApplyContent };

        /// <summary>A notice's short form for a narrow bar, the outcome first (a critic, 2.1.0: what failed was the part cut off).</summary>
        static string ShortNotice(string notice)
        {
            if (notice.StartsWith("Done, with failures")) return "Some failed: see Last Run.";
            if (notice.StartsWith("Not applied: changed since Generate")) return "Not applied: Generate again.";
            if (notice.StartsWith("Nothing was generated")) return "Nothing was generated.";
            if (notice.StartsWith("Restored ")) { int dot = notice.IndexOf('.'); return dot > 0 ? notice.Substring(0, dot + 1) : notice; }
            return notice;
        }

        /// <summary>The first of <paramref name="texts"/> that fits the bar (beside its buttons, or on its own line); else the last.</summary>
        string Fitting(float width, params string[] texts)
        {
            float room = BottomBarHeight > BaviGui.OneLineRunBarHeight ? width - 16f
                : width - BaviGui.RunBarButtonsWidth(RestoreReview.ButtonContent, BarButtons, 2);
            foreach (string t in texts) if (BaviGui.Fit(BaviGui.DimLabelStyle, t, 4f) <= room) return t;
            return texts[texts.Length - 1];
        }

        // ── Restore to Original (2.1.0, Docs/46) ──

        /// <summary>
        /// The smallest width the window may have: its bar's four buttons never overlap (2.1.0: Restore… added one; about 508 px,
        /// was 400). Below about 595 px the status goes on a line of its own above the buttons (BaviGui.RunBarHeight).
        /// </summary>
        internal static float SmallestWidth =>
            Mathf.Max(400f, BaviGui.RunBarButtonsWidth(RestoreReview.ButtonContent, BarButtons, 2) + 24f);

        /// <summary>Why Restore… is greyed, or null.</summary>
        string RestoreBlocker() =>
            _targetRoot == null ? "Pick a target root first: Restore… lists its meshes."
            : _discoveredTargets.Count == 0 ? "No skinned mesh under the target root." : null;

        static GUIContent RestoreButton(string blocker) =>
            blocker == null ? RestoreReview.ButtonContent : new GUIContent(RestoreReview.ButtonContent.text, blocker);

        /// <summary>The pop-up for every target mesh the window lists (never its source); the ticked ones start ticked.</summary>
        void OpenRestore()
        {
            if (this == null) return;
            RestoreReview.Open(() =>
                {
                    if (this == null || _targetRoot == null) return null;
                    var renderers = new List<Renderer>();
                    foreach (TargetInfo t in _discoveredTargets) if (t?.Renderer != null && t.Renderer != _sourceRenderer) renderers.Add(t.Renderer);
                    return renderers;
                },
                () => _targetRoot != null ? _targetRoot.transform : null,
                r => _discoveredTargets.Exists(t => t != null && t.Renderer == r && t.IsEnabled),
                null,
                restored =>
                {
                    if (this == null) return;
                    _startMeshes.Clear();
                    RefreshTargets();
                    _viewDirty = true;
                    if (restored > 0)
                    {
                        _notice = $"Restored {restored} {(restored == 1 ? "mesh" : "meshes")} to the original. Ctrl+Z undoes.";
                        _noticeKind = BaviGui.StatusKind.Done;
                    }
                    Repaint();
                });
        }

        /// <summary>
        /// The last Apply is on show: every renderer it wrote shows what it wrote (under a view, the mesh under it). After a
        /// Restore or an Undo it is not, and the bar offers Apply again (2.1.0, Docs/46: it said "Applied").
        /// </summary>
        bool AppliedOnShow()
        {
            if (_generated == null || _applied != _generated) return false;
            int shown = 0;
            foreach (MeshAssetMapping m in _applied.Written)
            {
                if (m == null || m.Renderer == null) continue;
                if (!OnShow(m)) return false;
                shown++;
            }
            return shown > 0;
        }

        /// <summary>The renderer shows what this mapping wrote.</summary>
        static bool OnShow(MeshAssetMapping m) =>
            m != null && m.Renderer != null && m.Renderer.sharedMesh == m.GeneratedMesh;

        /// <summary>
        /// Runs what the bar asked for, at the start of the next layout pass, before anything is drawn: run at the end of a
        /// pass, Generate changed what the following repaint drew (a row more than the layout had: Unity's "Getting control
        /// N's position" error, seen in the captures).
        /// </summary>
        internal void RunRequestedActions()
        {
            if (_generateRequested)
            {
                _generateRequested = false;
                Generate();
                Repaint();
            }
            if (_applyRequested)
            {
                _applyRequested = false;
                Apply();
                Repaint();
            }
            if (_copyRequested)
            {
                _copyRequested = false;
                OpenCopyToComponent();
            }
        }

        // ── Copy to Component, and the way back ──

        /// <summary>Opens the review that copies the window's source, ticks, mask and settings into a component group.</summary>
        void OpenCopyToComponent(string onlyShape = null)
        {
            EndTextEdit();
            RefreshBlendShapes();
            RefreshTargets();
            CopyToComponentWindow.Draft draft = CopyDraft();
            if (onlyShape != null)
            {
                // A shape's ⋮ (2.1.0, eleventh round): this shape only, with the window's settings, meshes and active shapes.
                System.Func<CopyToComponentWindow.Draft> all = draft.Rebuild;
                System.Func<CopyToComponentWindow.Draft> one = null;
                one = () =>
                {
                    CopyToComponentWindow.Draft d = all != null ? all() : null;
                    if (d == null) return null;
                    d.Shapes.Clear();
                    d.Shapes.Add(onlyShape);
                    d.Rebuild = one;   // the review rebuilds it each pass: still this shape only
                    return d;
                };
                draft.Shapes.Clear();
                draft.Shapes.Add(onlyShape);
                draft.Rebuild = one;
            }
            CopyToComponentWindow.Show(draft);
        }

        /// <summary>What Copy to Component copies, as the window stands now (the review asks again before it copies).</summary>
        CopyToComponentWindow.Draft CopyDraft()
        {
            var draft = new CopyToComponentWindow.Draft
            {
                Root = _targetRoot,
                Source = _sourceRenderer,
                MaskName = maskName,
                MaskInvert = maskInvert,
                MaskSkip = maskSkipMissing,
                OverrideExisting = overrideExistingBlendshapes,
                WindowSettings = Settings(),
                MaskWords = MaskWords(),
                Held = CopyHeld(heldShapes),
                TargetActive = CopyTargetActive(targetActiveShapes),
                FromScene = activeFromScene,
                ShrinkByName = shrinkByName,
                ShrinkByShape = shrinkByShape,
            };
            foreach (string name in _shapeNames) if (_tickedShapes.Contains(name)) draft.Shapes.Add(name);
            foreach (string name in _shapeNames) if (IsInvertedExplicit(name)) draft.Inverted.Add(name);   // Transfer Inverted carried
            foreach (TargetInfo t in EnabledTargets()) draft.Targets.Add(t.Renderer);
            foreach (TargetInfo t in LeftOutTargets()) draft.LeftOut.Add(t.Renderer);
            foreach (string name in GroupSettings.All())
            {
                System.Reflection.FieldInfo f = typeof(ShapeTransferWindow).GetField(name,
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (f != null) draft.Settings[name] = f.GetValue(this);
            }
            if (_generated != null && !IsCurrent(_generated))
                draft.GenerationNote = "Generated was made with other settings: the copy takes the settings as they are now.";
            // A target that shows a written mesh (this window's or any transfer's): at upload the group would start from it.
            foreach (SkinnedMeshRenderer r in draft.Targets)
                if (r != null && StartMeshOf(r) != r.sharedMesh && !draft.Written.Contains(r)) draft.Written.Add(r);
            draft.Revert = renderers =>
            {
                // Back on the mesh a run starts from, with Undo in the copy's step; no file is deleted, the mappings stay.
                foreach (SkinnedMeshRenderer r in renderers) BlendShapeWriter.ReturnToOriginal(r, StartMeshOf(r), "Copy to Component");
                _applied = null;
                RefreshTargets();
            };
            draft.Rebuild = CopyDraft;
            draft.Done = text =>
            {
                _notice = text;
                _noticeKind = BaviGui.StatusKind.Done;
                Repaint();
            };
            return draft;
        }

        /// <summary>
        /// A component group's ⋮ ▸ Open in Advanced Shape Transfer: the window takes its source, avatar, shapes, target
        /// meshes, mask and settings, so it can be generated, compared and copied back.
        /// </summary>
        internal static void OpenGroup(ShapeTransferComponent component, TransferGroup group, GameObject root)
        {
            OpenWith(group.sourceRenderer, root);
            ShapeTransferWindow window = GetWindow<ShapeTransferWindow>(Title, false);
            window.TakeGroup(component, group);
        }

        void TakeGroup(ShapeTransferComponent component, TransferGroup group)
        {
            EndTextEdit();
            RefreshBlendShapes();
            RefreshTargets();
            SetSettings(ShapeTransferSettings.FromComponentGroup(component, group));
            stripEmptyShapes = component.stripEmptyShapes;
            emptyThreshold = component.emptyThreshold;
            bool mask = group.overrideMask && !string.IsNullOrEmpty(group.maskName);
            maskName = mask ? group.maskName : "";
            maskInvert = mask && group.maskInvert;
            maskSkipMissing = mask && group.maskSkipMissing;
            heldShapes = CopyHeld(group.heldShapes);   // 2.1.0
            targetActiveShapes = CopyTargetActive(group.targetActiveShapes);
            activeFromScene = group.activeFromScene;   // 2.1.0, eleventh round
            shrinkByName = group.shrinkByName;   // 2026-11-24
            shrinkByShape = group.shrinkByShape;
            _tickedShapes.Clear();
            _invertedShapes.Clear();
            bool scaled = !Mathf.Approximately(group.globalMultiplier, 1f);
            foreach (BlendShapeEntry e in group.blendShapes ?? new BlendShapeEntry[0])
            {
                if (e == null || string.IsNullOrEmpty(e.name)) continue;
                _tickedShapes.Add(e.name);
                if (e.inverted) _invertedShapes.Add(e.name);   // Transfer Inverted, as the group has it
                scaled |= !Mathf.Approximately(e.multiplier, 1f);
            }
            // The group's meshes, found as the build finds them (ShapeTransferService.ResolveGroupTargets: its pattern
            // ignores case, a bad pattern matches every mesh, All leaves out the excluded ones); a listed mesh outside the
            // window's target root is named.
            var wanted = new HashSet<SkinnedMeshRenderer>();
            foreach (TargetInfo t in ShapeTransferService.ResolveGroupTargets(group, _targetRoot)) wanted.Add(t.Renderer);
            int outside = 0;
            if (group.targetMode != TargetMode.All)
                foreach (SkinnedMeshRenderer r in group.manualTargets ?? new SkinnedMeshRenderer[0])
                {
                    if (r == null || r.gameObject.CompareTag("EditorOnly")) continue;
                    if (!_discoveredTargets.Exists(t => t != null && t.Renderer == r)) outside++;
                }
            foreach (TargetInfo t in _discoveredTargets)
                if (t != null && t.Renderer != null) t.IsEnabled = wanted.Contains(t.Renderer);
            _shapesOnTargets = null;
            So.Update();
            _viewDirty = true;
            _notice = $"Opened group '{group.groupName}'." + (scaled
                ? " It scales its shapes (×), which this window does not: Generate shows them at × 1."
                : " Generate to see it; Copy to Component writes it back.")
                + (outside > 0 ? $" {outside} of its meshes are not under the target root: not shown, and kept if copied back." : "");
            _noticeKind = scaled ? BaviGui.StatusKind.Warning : BaviGui.StatusKind.Done;
            Repaint();
        }

        static string Duration(double ms) => ms >= 1000.0 ? $"{ms / 1000.0:0.0} s" : $"{ms:0} ms";
    }
}
