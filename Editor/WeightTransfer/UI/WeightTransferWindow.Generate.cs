using System;
using System.Collections.Generic;
using System.Text;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// GENERATE AND APPLY (2.1.0, fourteenth round; the owner: "Generate and Apply should replace the singular Transfer
    /// Weights button"), as in Advanced Shape Transfer:
    ///
    /// | Button | Does |
    /// |---|---|
    /// | Generate | Solves every ticked mesh in memory (<see cref="WeightTransferRequest.PreviewOnly"/>): no file, no renderer changed. The viewer shows it as Generated |
    /// | Apply | Writes the generated weights as they are, with nothing solved again (<see cref="WeightTransferService.Apply"/>): new mesh versions, as a run wrote them. Last run can revert them |
    ///
    /// Apply is greyed once anything a generation depends on has changed (the stamp: the settings, the source, the ticked
    /// meshes, the mask, Active shapes, and the bones' pose while the pose is Scene); the bar names what changed.
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent GenerateContent = new GUIContent("Generate",
            "Solve the weights of every ticked mesh with the settings above, in memory: nothing is written and no renderer " +
            "changes. The viewer shows the result as Generated.");
        static readonly GUIContent ApplyContent = new GUIContent("Apply",
            "Write the generated weights as they are, with nothing solved again: each ticked mesh gets a new mesh version, " +
            "and its renderer shows it. Last Run can revert them.");

        /// <summary>One Generate: its result (in memory), what it depended on, and how it was measured.</summary>
        sealed class Generation
        {
            public WeightTransferResult Result;
            public Dictionary<string, string> Parts;
            public DateTime At;
            public long Ms;
            public PositionMode Mode;
            public TransferPose Pose;
            public float Spread;
            /// <summary>The settings it ran with (the viewer's Step key names their thresholds).</summary>
            public WeightTransferSettings Settings;
            public List<BlendShapeActivation> SourceActive;
            public List<TargetShapeActivation> TargetActive;
            public readonly HashSet<SkinnedMeshRenderer> Targets = new HashSet<SkinnedMeshRenderer>();

            public WeightTransferTargetResult Of(SkinnedMeshRenderer renderer)
            {
                if (Result == null) return null;
                foreach (WeightTransferTargetResult r in Result.Results)
                    if (r != null && r.Renderer == renderer) return r;
                return null;
            }
        }

        Generation _generated;
        // The generation an Apply wrote and the meshes still show; cleared by Revert Last Run.
        Generation _applied;
        bool _generateRequested, _applyRequested;
        // What the stamp holds now (settled on the layout event).
        Dictionary<string, string> _stampNow = new Dictionary<string, string>();
        // The stamp a notice was shown at: once it changes the notice gives way to the status.
        string _noticeStamp;

        // ── The stamp ──

        /// <summary>
        /// Everything a generation depends on, part by part (so the bar can say what changed). A renderer showing what the
        /// last Apply wrote counts as the mesh it was generated from: after Apply the generation is still current.
        /// </summary>
        Dictionary<string, string> StampParts()
        {
            var parts = new Dictionary<string, string>();
            parts["the settings"] = JsonUtility.ToJson(_settings);
            Mesh sourceMesh = _sourceRenderer != null ? _sourceRenderer.sharedMesh : null;
            parts["the source"] = _sourceRenderer == null ? "none" : $"{_sourceRenderer.GetInstanceID()}:{MeshKey(sourceMesh)}";
            var meshes = new StringBuilder();
            var shapes = new StringBuilder();
            shapes.Append(_activeFromScene ? "scene;" : "lists;");
            if (_activeFromScene) AppendWeights(shapes, _sourceRenderer);
            else
            {
                foreach (BlendShapeActivation a in _heldShapes) shapes.Append(a.Name).Append('=').Append(a.Weight).Append(',');
                foreach (TargetShapeActivation a in _targetActive)
                    shapes.Append(a.Renderer != null ? a.Renderer.GetInstanceID() : 0).Append(':').Append(a.Name).Append('=').Append(a.Weight).Append(',');
            }
            var pose = new StringBuilder();
            bool scenePose = _settings.PositionMode == PositionMode.BakedPose && _settings.TransferPose == TransferPose.Scene;
            if (scenePose) AppendPose(pose, _sourceRenderer);
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null || !t.IsEnabled) continue;
                meshes.Append(t.Renderer.GetInstanceID()).Append(':').Append(MeshKey(StartMesh(t.Renderer))).Append(';');
                if (_activeFromScene) AppendWeights(shapes, t.Renderer);
                if (scenePose) AppendPose(pose, t.Renderer);
            }
            parts["the ticked meshes"] = meshes.ToString();
            parts["the mask"] = string.IsNullOrEmpty(_maskName) ? "none" : $"{_maskName}|{_maskInvert}|{_maskSkipMissing}";
            parts["the Lock"] = _lock == null || _lock.IsEmpty ? "none" : JsonUtility.ToJson(_lock);
            parts["Active Shapes"] = shapes.ToString();
            parts["the bones' pose"] = pose.ToString();
            // The bones' names and parents: the transfer pairs bones by name, so renaming one (the bone name check's fix)
            // makes the generation out of date (a review: Apply was still offered after the rename).
            // Kept from the last check (settled with the Bones card's rows), not counted again on every layout event.
            parts["the bone names"] = _seenBoneSignature.ToString();
            return parts;
        }

        /// <summary>The first of <paramref name="texts"/> the run bar's status has room for beside Generate and Apply, else the last.</summary>
        string Fitting(params string[] texts)
        {
            _fitShortest = texts[texts.Length - 1];
            float room = BottomBarHeight > BaviGui.OneLineRunBarHeight ? position.width - 16f
                : position.width - BaviGui.RunBarButtonsWidth(RestoreReview.ButtonContent, new[] { GenerateContent, ApplyContent }, 1);
            foreach (string t in texts) if (BaviGui.Fit(BaviGui.DimLabelStyle, t, 4f) <= room) return t;
            return texts[texts.Length - 1];
        }

        /// <summary>"Ready: 4 meshes": the ready line without its source, for a narrow bar (2.1.0: Restore… takes room).</summary>
        string ShortReady()
        {
            int n = 0;
            foreach (TargetInfo t in _discoveredTargets) if (t != null && t.Renderer != null && t.IsEnabled) n++;
            return $"Ready: {n} {(n == 1 ? "mesh" : "meshes")}";
        }

        static string MeshKey(Mesh mesh) => mesh == null ? "none" : mesh.GetInstanceID() + "/" + mesh.vertexCount;

        static void AppendWeights(StringBuilder s, SkinnedMeshRenderer r)
        {
            Mesh mesh = r != null ? r.sharedMesh : null;
            if (mesh == null) return;
            // The weights the scene shows, Modular Avatar's Shape Changers included (2.1.0): switching outfits changes them.
            Dictionary<string, float> changed = SceneShapes.ChangedOn(r);
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                float w = SceneShapes.Weight(r, i, changed);
                if (w != 0f) s.Append(i).Append('=').Append(w.ToString("0.###")).Append(',');
            }
            s.Append('|');
        }

        /// <summary>The renderer's bones where they are now (rounded to 0.1 mm and 0.01°): the scene pose a Scene run measures in.</summary>
        static void AppendPose(StringBuilder s, SkinnedMeshRenderer r)
        {
            if (r == null || r.bones == null) return;
            unchecked
            {
                long hash = 17;
                foreach (Transform b in r.bones)
                {
                    if (b == null) continue;
                    Vector3 p = b.position;
                    Quaternion q = b.rotation;
                    hash = hash * 31 + Mathf.RoundToInt(p.x * 1e4f);
                    hash = hash * 31 + Mathf.RoundToInt(p.y * 1e4f);
                    hash = hash * 31 + Mathf.RoundToInt(p.z * 1e4f);
                    hash = hash * 31 + Mathf.RoundToInt(q.x * 1e4f) + 7 * Mathf.RoundToInt(q.y * 1e4f) + 13 * Mathf.RoundToInt(q.z * 1e4f);
                }
                s.Append(hash).Append(';');
            }
        }

        /// <summary>The mesh a renderer showed before the last Apply, while it shows what that Apply wrote; else the mesh it shows.</summary>
        Mesh StartMesh(SkinnedMeshRenderer renderer)
        {
            Mesh shown = renderer != null ? renderer.sharedMesh : null;
            if (_applied != null && _lastRun != null)
                foreach (WeightMeshAssetMapping m in _lastRun.Mappings)
                    if (m != null && m.Renderer == renderer && m.GeneratedMesh == shown) return m.OriginalMesh;
            return shown;
        }

        static string StampText(Dictionary<string, string> parts)
        {
            var s = new StringBuilder();
            foreach (KeyValuePair<string, string> p in parts) s.Append(p.Key).Append('=').Append(p.Value).Append('\n');
            return s.ToString();
        }

        bool IsCurrent(Generation gen) => gen != null && SameParts(gen.Parts, _stampNow);

        static bool SameParts(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            foreach (KeyValuePair<string, string> p in a)
                if (!b.TryGetValue(p.Key, out string v) || v != p.Value) return false;
            return true;
        }

        List<string> ChangesSince(Generation gen)
        {
            var changed = new List<string>();
            foreach (KeyValuePair<string, string> p in gen.Parts)
                if (!_stampNow.TryGetValue(p.Key, out string v) || v != p.Value) changed.Add(p.Key);
            return changed;
        }

        // ── The bar at the foot ──

        void DrawBottomBar(Rect r)
        {
            string stamp = StampText(_stampNow);
            if (!string.IsNullOrEmpty(_notice))
            {
                if (_noticeStamp == null) _noticeStamp = stamp;
                else if (_noticeStamp != stamp) ClearNotice();
            }
            bool current = IsCurrent(_generated);
            string text;
            _fitShortest = null;
            BaviGui.StatusKind kind = BaviGui.StatusKind.Waiting;
            int meshes = _generated != null ? _generated.Result.Results.Count : 0;
            if (!string.IsNullOrEmpty(_notice)) { text = _notice; kind = _noticeKind; }
            else if (_blocker != null) text = _blocker;
            else if (_generated == null)
            {
                // The bone name check's warnings (bones missing, not the toes) in the warning colour; Generate still runs.
                // The words that fit: the whole line, then shorter ones (a review: a fixed width still cut them).
                string bones = BoneNameCheck.Short(_boneCheck);
                text = bones == null ? Fitting((_ready ?? "") + " Generate solves them in memory; nothing is written.", _ready ?? "", ShortReady())
                    : Fitting((_ready ?? "") + " " + bones + " (see Bones).", "Ready, but " + bones + " (see Bones).", bones + " (see Bones).");
                if (bones != null) kind = BaviGui.StatusKind.Warning;
            }
            else if (!current)
            {
                text = "Changed since Generate: " + string.Join(", ", ChangesSince(_generated)) + ". Generate again before Apply.";
                kind = BaviGui.StatusKind.Warning;
            }
            else if (AppliedOnShow())
            {
                text = $"Applied at {_generated.At:HH:mm}. Last Run can revert it.";
                kind = BaviGui.StatusKind.Done;
            }
            else
            {
                // Short enough for a 460 px window (a critic: it was cut there); the switch moved up by Restore…'s width (2.1.0).
                text = position.width < 560f + RestoreWidth
                    ? $"Generated {_generated.At:HH:mm} · {meshes} {(meshes == 1 ? "mesh" : "meshes")} to apply"
                    : $"Generated {_generated.At:HH:mm} ({Elapsed(_generated.Ms)}) · Apply writes {meshes} {(meshes == 1 ? "mesh" : "meshes")}";
                int asked = _generated.Targets.Count;
                if (meshes < asked)
                {
                    text += $" {asked - meshes} could not be solved: the Console says why.";
                    kind = BaviGui.StatusKind.Warning;
                }
                else if (BoneNameCheck.Short(_boneCheck) is string bones)
                {
                    text = Fitting(text + " · " + bones + " (see Bones)", $"Generated {_generated.At:HH:mm} · {bones} (see Bones)", bones + " (see Bones)");
                    kind = BaviGui.StatusKind.Warning;
                }
            }
            // The shortest form decides one line or two (the window's next Layout), so a two-line bar goes back to one.
            string shortest = _fitShortest ?? text;
            if (shortest != _barShortest) { _barShortest = shortest; Repaint(); }
            bool canApply = _blocker == null && current && !AppliedOnShow() && meshes > 0;
            string restoreBlocker = RestoreBlocker();
            int clicked = BaviGui.RunBar(r, RestoreButton(restoreBlocker), restoreBlocker == null, new[] { GenerateContent, ApplyContent },
                new[] { _blocker == null, canApply }, canApply ? 1 : 0, text, kind, out bool restore);
            if (clicked == 0) _generateRequested = true;
            else if (clicked == 1) _applyRequested = true;
            if (restore) EditorApplication.delayCall += OpenRestore;
            if (clicked >= 0) Repaint();
        }

        // ── Restore to Original (2.1.0, Docs/46) ──

        static float RestoreWidth => BaviGui.Fit(EditorStyles.miniButton, RestoreReview.ButtonContent.text, 16f) + 8f + 2f * BaviGui.Gap;

        /// <summary>Why Restore… is greyed, or null.</summary>
        string RestoreBlocker() =>
            _targetRoot == null ? "Pick a target root first: Restore… lists its meshes."
            : _discoveredTargets.Count == 0 ? "No skinned mesh under the target root." : null;

        static GUIContent RestoreButton(string blocker) =>
            blocker == null ? RestoreReview.ButtonContent : new GUIContent(RestoreReview.ButtonContent.text, blocker);

        /// <summary>The pop-up for every target mesh the window lists; the ticked ones start ticked.</summary>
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
                    _rediscoverPending = true;
                    if (restored > 0) SetNotice($"Restored {restored} {(restored == 1 ? "mesh" : "meshes")} to the original. Ctrl+Z undoes.", BaviGui.StatusKind.Done);
                    Repaint();
                });
        }

        /// <summary>
        /// The last Apply is on show: every renderer it wrote shows what it wrote (under a view, the mesh under it). After a
        /// Restore or an Undo it is not, and the bar offers Apply again (2.1.0, Docs/46: it said "Applied").
        /// </summary>
        bool AppliedOnShow()
        {
            if (_generated == null || _applied != _generated || _lastRun == null) return false;
            int shown = 0;
            foreach (WeightMeshAssetMapping m in _lastRun.Mappings)
            {
                if (m == null || m.Renderer == null) continue;
                if (!OnShow(m)) return false;
                shown++;
            }
            return shown > 0;
        }

        /// <summary>The renderer shows what this mapping wrote.</summary>
        static bool OnShow(WeightMeshAssetMapping m) =>
            m != null && m.Renderer != null && m.Renderer.sharedMesh == m.GeneratedMesh;

        /// <summary>
        /// Runs what the bar asked for at the start of the next layout pass, before anything is drawn (as in Advanced Shape
        /// Transfer: run at the end of a pass, the next repaint drew rows the layout did not have).
        /// </summary>
        void RunRequestedActions()
        {
            if (_generateRequested)
            {
                _generateRequested = false;
                Sync();   // what Blocker reads (the source's bones, the targets) is settled here
                Generate();
            }
            if (_applyRequested)
            {
                _applyRequested = false;
                Apply();
            }
        }

        // ── Generate ──

        void Generate()
        {
            // Look again right before the run, so meshes added or masks painted since are used; the ticks stay.
            if (_targetRoot != null) Rediscover(refreshMasks: true);
            _maskEntry = FindMaskEntry(_maskName);
            string blocker = Blocker();
            if (blocker != null)
            {
                SetNotice(blocker, BaviGui.StatusKind.Error);
                return;
            }
            var targets = new List<WeightTransferTarget>();
            foreach (TargetInfo t in _discoveredTargets)
            {
                if (t == null || t.Renderer == null || !t.IsEnabled) continue;
                targets.Add(new WeightTransferTarget { Renderer = t.Renderer, Name = t.Name, IsEnabled = true });
            }
            WeightTransferRequest request = BuildRequest(targets);
            request.PreviewOnly = true;
            Dictionary<string, string> parts = StampParts();
            WeightTransferResult result;
            try
            {
                result = WeightTransferService.Execute(request);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                SetNotice("Generate stopped with an error. The Console has the details.", BaviGui.StatusKind.Error);
                return;
            }
            if (result == null || !result.Success || result.Results.Count == 0)
            {
                DestroyPreviews(result);
                SetNotice("Nothing was generated. The Console says why.", BaviGui.StatusKind.Error);
                return;
            }
            // The old generation's in-memory meshes: Apply wrote copies of its own, so they are never shown by a renderer.
            if (_generated != null) DestroyPreviews(_generated.Result);
            _generated = new Generation
            {
                Result = result,
                Parts = parts,
                At = DateTime.Now,
                Ms = result.ElapsedMs,
                Mode = request.PositionMode,
                Pose = request.TransferPose,
                Spread = request.LegSpreadDegrees,
                Settings = _settings.Clone(),
                SourceActive = request.SourceBlendShapes != null ? new List<BlendShapeActivation>(request.SourceBlendShapes) : new List<BlendShapeActivation>(),
                TargetActive = request.TargetShapesActive != null ? new List<TargetShapeActivation>(request.TargetShapesActive) : new List<TargetShapeActivation>(),
            };
            foreach (WeightTransferTarget t in targets) _generated.Targets.Add(t.Renderer);
            _stampNow = parts;
            ClearNotice();
            ViewerGenerated();
        }

        /// <summary>A generation's in-memory meshes (never files): destroyed when it is replaced or the window closes.</summary>
        static void DestroyPreviews(WeightTransferResult result)
        {
            if (result == null || !result.PreviewOnly) return;
            foreach (WeightTransferTargetResult r in result.Results)
                if (r?.GeneratedMesh != null && !EditorUtility.IsPersistent(r.GeneratedMesh)) Object.DestroyImmediate(r.GeneratedMesh);
        }

        // ── Apply ──

        void Apply()
        {
            Generation gen = _generated;
            if (gen == null || !IsCurrent(gen) || _blocker != null) return;
            // The same stale-cache rule as before: instance ids can be reused after a reload.
            _originalMeshes.Clear();
            WeightTransferResult result;
            try
            {
                result = WeightTransferService.Apply(gen.Result, string.IsNullOrEmpty(_outputFolder) ? null : _outputFolder, _originalMeshes);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                SetNotice("Apply stopped with an error. The Console has the details.", BaviGui.StatusKind.Error);
                return;
            }
            int asked = gen.Result.Results.Count;
            _lastRun = new LastRun { Result = result, Requested = asked };
            _lastRun.Mappings.AddRange(result.AssetMappings);
            int written = result.Results.Count;
            if (written > 0) _applied = gen;
            _stampNow = StampParts();
            if (written == 0) SetNotice("Nothing was written. The Console says why.", BaviGui.StatusKind.Error);
            else if (written < asked)
                SetNotice($"Wrote {written} of {asked} meshes. The Console says why the others were skipped.", BaviGui.StatusKind.Warning);
            else ClearNotice();
            LastRunFold.Open = true;
            _bonesDirty = true;
        }
    }
}
