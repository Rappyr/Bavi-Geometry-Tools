using System.Collections.Generic;
using System.Diagnostics;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// GENERATE, THEN APPLY (2.1.0; the owner: "a two-step process. Generate, and be able to view it, audit it, basically,
    /// and then apply it", as the other transfers do).
    ///
    /// | Rule | Why |
    /// |---|---|
    /// | Generate builds the output mesh in memory (<see cref="SimpleShapeWriter.BuildMesh"/>): every ticked shape, nothing written | The viewer shows on the target exactly what Apply writes |
    /// | Apply opens the review, then writes that mesh as it is (<see cref="SimpleShapeTransfer.Execute(SimpleTransferRequest, SimpleTransferPlan, Mesh)"/>), nothing computed again | What is on show and what is written can never differ |
    /// | Apply only while the window's stamp equals Generated's (the meshes, the match and its settings, your fixes, the ticks, the Output switches) | A change after Generate is never written unseen; the bar names what changed |
    /// | The write is a new versioned copy through the save system, the renderer pointed at it (as before 2.1.0) | The target mesh is never changed |
    /// </summary>
    public partial class SimpleShapeTransferWindow
    {
        /// <summary>One Generate: what it was made from (its stamp, in parts so the bar can name a change) and the mesh it built.</summary>
        sealed class Generation
        {
            public string MeshesKey, MatchKey, ShapesKey, OutputKey;
            public SimpleTransferRequest Request;
            /// <summary>The built mesh, in memory (HideAndDontSave) until Apply writes it.</summary>
            public Mesh Mesh;
            public int ShapeCount;
            public System.DateTime At, AppliedAt;
            public double Ms;
            /// <summary>
            /// What Apply wrote; null before. The first Apply writes <see cref="Mesh"/> itself, which is then an asset. An Apply
            /// after that (the renderer went back by Ctrl+Z or Restore…) writes a copy of it as the next version.
            /// </summary>
            public Mesh Written;
            public string Stamp => MeshesKey + "#" + MatchKey + "#" + ShapesKey + "#" + OutputKey;
        }

        Generation _generated;
        bool _generateRequested, _applyRequested;

        static readonly GUIContent GenerateContent = new GUIContent("Generate",
            "Build every ticked shape on the target, in memory: nothing is written. The viewer then shows them on the target.");
        static readonly GUIContent ApplyContent = new GUIContent("Apply…",
            "Review, then write the generated result as it is: a new version of the target " +
            "mesh, assigned to the renderer. The target mesh itself is never changed.");

        // ── The stamp ──

        static string MeshKey(Mesh m) =>
            m == null ? "none" : $"{m.GetInstanceID()}:{m.vertexCount}:{m.blendShapeCount}:{EditorUtility.GetDirtyCount(m)}";

        string MeshesKeyNow() => MeshKey(_source.IsUsable ? _source.Mesh : null) + "|" + MeshKey(_target.IsUsable ? _target.Mesh : null);
        string MatchKeyNow() => SettingsKey() + "|" + _decisions.Version;
        string ShapesKeyNow() => string.Join("\u001f", TickedShapeNames());
        string OutputKeyNow() => $"{_clearExisting}|{_addBasisDifference}|{(_addBasisDifference ? _basisDifferenceName : "")}";
        string StampNow() => MeshesKeyNow() + "#" + MatchKeyNow() + "#" + ShapesKeyNow() + "#" + OutputKeyNow();

        List<string> TickedShapeNames()
        {
            var names = new List<string>();
            var mesh = _source.IsUsable ? _source.Mesh : null;
            if (mesh != null)
                foreach (int i in TickedShapeIndices())
                    if (i >= 0 && i < mesh.blendShapeCount) names.Add(mesh.GetBlendShapeName(i));
            return names;
        }

        bool IsCurrent(Generation gen) => gen != null && gen.Stamp == StampNow();

        /// <summary>What changed since Generate, in the window's words.</summary>
        List<string> ChangesSince(Generation gen)
        {
            var changes = new List<string>();
            if (gen.MeshesKey != MeshesKeyNow()) changes.Add("a mesh");
            if (gen.MatchKey != MatchKeyNow()) changes.Add("the match or your fixes");
            if (gen.ShapesKey != ShapesKeyNow()) changes.Add("the ticked shapes");
            if (gen.OutputKey != OutputKeyNow()) changes.Add("Output");
            return changes;
        }

        // ── Generate ──

        void Generate()
        {
            GUI.FocusControl(null);
            EnsureMatch();
            string blocker = TransferBlocker();
            if (blocker != null) { SetNotice(blocker, true); return; }
            var request = BuildRequest();
            var plan = SimpleShapeTransfer.Plan(request);
            if (!plan.CanWrite) { SetNotice(string.Join(" ", plan.Problems), true); return; }
            var watch = Stopwatch.StartNew();
            Mesh built;
            try
            {
                built = SimpleShapeWriter.BuildMesh(request);
            }
            catch (System.Exception e)
            {
                SetNotice("Generate failed: " + e.Message + (_generated != null ? " The last generated result is kept." : ""), true);
                UnityEngine.Debug.LogException(e);
                return;
            }
            built.hideFlags = HideFlags.HideAndDontSave;
            DropGenerated();
            _generated = new Generation
            {
                MeshesKey = MeshesKeyNow(), MatchKey = MatchKeyNow(), ShapesKey = ShapesKeyNow(), OutputKey = OutputKeyNow(),
                Request = request, Mesh = built, ShapeCount = plan.ShapeCount, At = System.DateTime.Now, Ms = watch.Elapsed.TotalMilliseconds,
            };
            // Show a generated shape at once, so the target moves (the Shape row picks the first when none is picked).
            if (PreviewShapeIndex() < 0 && _source.Mesh != null)
                foreach (string name in TickedShapeNames()) { _previewShapeName = name; break; }
            SetNotice(null, false);
            SyncPreviewShape();
        }

        /// <summary>Frees the generated mesh unless Apply made it an asset.</summary>
        void DropGenerated()
        {
            if (_generated?.Mesh != null && !EditorUtility.IsPersistent(_generated.Mesh)) DestroyImmediate(_generated.Mesh);
            _generated = null;
        }

        // ── Apply ──

        void Apply()
        {
            Generation gen = _generated;
            if (gen == null) return;
            if (!IsCurrent(gen))
            {
                SetNotice("Not applied: changed since Generate (" + string.Join(", ", ChangesSince(gen)) + "). Generate again.", true);
                return;
            }
            // The output path and the warnings as they are now; the shapes are Generated's.
            gen.Request.OutputFolder = string.IsNullOrEmpty(MeshOutputFolder.Folder) ? null : MeshOutputFolder.Folder;
            var plan = SimpleShapeTransfer.Plan(gen.Request);
            var lines = new List<string>
            {
                "Method|" + MethodText(),
                "Fixed by Hand|" + (_decisions.IsEmpty ? "nothing" : _decisions.Count.ToString()),
                "Generated|" + $"{gen.At:HH:mm}, written as it is"
            };
            if (gen.Request.AddBasisDifference) lines.Add($"Fit-to-source shape|added as '{gen.Request.BasisDifferenceName}'");
            SimpleTransferReviewWindow.Show(plan, lines, () =>
                // Run after the review has closed, outside its GUI pass.
                EditorApplication.delayCall += () => RunApply(gen, plan));
        }

        void RunApply(Generation gen, SimpleTransferPlan plan)
        {
            if (this == null || gen != _generated || !IsCurrent(gen))
            {
                if (this != null) SetNotice("Not applied: changed while the review was open. Generate again.", true);
                return;
            }
            var result = SimpleShapeTransfer.Execute(gen.Request, plan, gen.Mesh);
            if (result.Success)
            {
                gen.Written = result.Mesh;
                gen.AppliedAt = System.DateTime.Now;
                _lastWritten = result.Mesh;
                SetNotice(result.Message, false);
                if (result.Mesh != null) EditorGUIUtility.PingObject(result.Mesh);
            }
            else SetNotice(result.Message, true);
            Repaint();
        }

        /// <summary>
        /// The last Apply is on show: the Target's renderer shows what it wrote (a mesh asset with no renderer: written at
        /// all). After a Restore or an Undo it is not, and Apply is offered again.
        /// </summary>
        bool AppliedOnShow()
        {
            Generation gen = _generated;
            if (gen?.Written == null) return false;
            Renderer r = gen.Request.TargetRenderer;
            if (r == null) return IsCurrent(gen);
            Mesh shown = r is SkinnedMeshRenderer s ? s.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
            return shown == gen.Written;
        }

        /// <summary>
        /// Runs what the bar asked for at the start of a layout pass, before anything is drawn (as Advanced Shape Transfer).
        /// Apply… goes on to the editor's loop instead: it opens the review, a modal window, whose own GUI loop run inside
        /// this unfinished pass broke the window's layout ("Invalid GUILayout state", the owner's console, 2026-11-23).
        /// </summary>
        void RunRequestedActions()
        {
            if (_generateRequested) { _generateRequested = false; Generate(); Repaint(); }
            if (_applyRequested)
            {
                _applyRequested = false;
                EditorApplication.update -= ApplyFromTheEditorLoop;
                EditorApplication.update += ApplyFromTheEditorLoop;
            }
        }

        /// <summary>
        /// Apply…, on the editor's next update: no GUI pass is running there. A one-shot update rather than delayCall,
        /// which a batch test run did not always reach (SimpleTransferWindowTests).
        /// </summary>
        void ApplyFromTheEditorLoop()
        {
            EditorApplication.update -= ApplyFromTheEditorLoop;
            if (this == null) return;
            Apply();
            Repaint();
        }

        // ── The bar at the foot ──

        string _noticeStamp;

        /// <summary>The shared run bar (Docs/37, rule 13): Restore… at the left, Generate and Apply… at the right.</summary>
        void DrawBottomBar(Rect r)
        {
            string blocker = TransferBlocker();
            string stampNow = StampNow();
            // A notice gives way once anything the stamp holds changes (Advanced Shape Transfer's rule).
            if (!string.IsNullOrEmpty(_notice))
            {
                if (_noticeStamp == null) _noticeStamp = stampNow;
                else if (_noticeStamp != stampNow) { SetNotice(null, false); _noticeStamp = null; }
            }
            else _noticeStamp = null;

            bool current = IsCurrent(_generated);
            bool applied = AppliedOnShow();
            string text;
            _fitShortest = null;
            BaviGui.StatusKind kind = BaviGui.StatusKind.Waiting;
            if (!string.IsNullOrEmpty(_notice)) { text = Fitting(r.width, _notice); kind = _noticeIsError ? BaviGui.StatusKind.Error : BaviGui.StatusKind.Done; }
            else if (blocker != null) text = Fitting(r.width, blocker, ShortBlocker(blocker));
            else if (_check != null && _check.Severity == 2)
            {
                text = _check.Verdict == MatchVerdict.NotSameMesh ? "Not the same mesh: use Advanced Shape Transfer." : "The match check advises against this transfer.";
                kind = BaviGui.StatusKind.Error;
            }
            else if (applied)
            {
                text = $"Applied at {_generated.AppliedAt:HH:mm}.";
                kind = BaviGui.StatusKind.Done;
            }
            else if (_generated == null)
            {
                int shapes = TickedShapeNames().Count + (_addBasisDifference ? 1 : 0);
                string n = $"{shapes} {(shapes == 1 ? "shape" : "shapes")}";
                text = Fitting(r.width, $"Generate makes {n} on {_target.Mesh.name}. Nothing is written.", $"Generate makes {n}.", n);
            }
            else if (!current)
            {
                text = Fitting(r.width, "Changed since Generate: " + string.Join(", ", ChangesSince(_generated)) + ". Generate again.", "Changed: Generate again.");
                kind = BaviGui.StatusKind.Warning;
            }
            else
            {
                string n = $"{_generated.ShapeCount} {(_generated.ShapeCount == 1 ? "shape" : "shapes")}";
                text = Fitting(r.width, $"Generated at {_generated.At:HH:mm} in {Duration(_generated.Ms)}. Apply writes {n}.", $"Generated · {n}", "Generated");
            }
            // The shortest form decides one line or two (the window's next Layout), so a two-line bar goes back to one.
            string shortest = _fitShortest ?? text;
            if (shortest != _barShortest) { _barShortest = shortest; Repaint(); }
            bool canGenerate = blocker == null;
            bool canApply = blocker == null && current && !applied;
            string restoreBlocker = RestoreBlocker();
            int clicked = BaviGui.RunBar(r, restoreBlocker == null ? RestoreReview.ButtonContent : new GUIContent(RestoreReview.ButtonContent.text, restoreBlocker),
                restoreBlocker == null, BarButtons, new[] { canGenerate, canApply }, canApply ? 1 : 0, text, kind, out bool restore);
            if (clicked == 0) _generateRequested = true;
            else if (clicked == 1) _applyRequested = true;
            if (clicked >= 0) Repaint();
            if (restore) EditorApplication.delayCall += OpenRestore;
        }

        static GUIContent[] BarButtons => new[] { GenerateContent, ApplyContent };

        /// <summary>The first of <paramref name="texts"/> that fits beside the bar's buttons; else the last.</summary>
        string Fitting(float width, params string[] texts)
        {
            _fitShortest = texts[texts.Length - 1];
            float room = BottomBarHeight > BaviGui.OneLineRunBarHeight ? width - 16f
                : width - BaviGui.RunBarButtonsWidth(RestoreReview.ButtonContent, BarButtons, 1);
            foreach (string t in texts) if (BaviGui.Fit(BaviGui.DimLabelStyle, t, 4f) <= room) return t;
            return texts[texts.Length - 1];
        }

        static string Duration(double ms) => ms >= 1000.0 ? $"{ms / 1000.0:0.0} s" : $"{ms:0} ms";

        // ── What the viewer shows on the target ──

        /// <summary>
        /// A generated shape's offsets on the target at a weight, read from the generated mesh (what Apply writes); null when
        /// nothing generated holds that shape.
        /// </summary>
        Vector3[] GeneratedOffsets(string shapeName, float weight)
        {
            Mesh mesh = _generated?.Mesh;
            if (mesh == null || _targetMatch == null || mesh.vertexCount != _targetMatch.VertexCount) return null;
            int index = mesh.GetBlendShapeIndex(shapeName);
            if (index < 0 || System.Array.IndexOf(_generated.ShapesKey.Split('\u001f'), shapeName) < 0) return null;
            return FrameBlend.At(mesh, index, weight);
        }
    }
}
