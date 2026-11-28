using System.Collections.Generic;
using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>The window's cards, top to bottom (see the class summary in ShapeTransferWindow.cs).</summary>
    public partial class ShapeTransferWindow
    {
        static readonly GUIContent MeshesTitle = new GUIContent("Meshes", "The source renderer whose shapes are transferred, and the meshes they are written onto");
        static readonly GUIContent ShapesTitle = new GUIContent("Shapes to Transfer", "The source's shapes: the ticked ones are copied onto the target meshes");
        static readonly GUIContent MatchingTitle = new GUIContent("Matching", "Controls how each target vertex finds its corresponding point on the source mesh.");
        static readonly GUIContent PositionsTitle = new GUIContent("Positions", "Where vertex positions are measured, and the welding of split vertices");
        static readonly GUIContent SmoothingTitle = new GUIContent("Smoothing", "The steps that run on the transferred offsets");
        static readonly GUIContent OutputTitle = new GUIContent("Output", "What the transfer writes, and where the meshes are saved");
        static readonly GUIContent LastRunTitle = new GUIContent("Last Run", "Shows meshes written or failed in the last transfer; Revert puts each renderer back on its previous mesh.");
        static readonly GUIContent SourceContent = new GUIContent("Source renderer", "The skinned mesh whose blendshapes are transferred. It is never modified.");
        static readonly GUIContent TargetRootContent = new GUIContent("Target root", "Every skinned mesh under this object, except the source, is listed as a target.");
        static readonly GUIContent ReplaceContent = new GUIContent("Replace existing shapes",
            "On: a target's own shape with the same name as a transferred one is replaced. Off: the target keeps its own and that shape is skipped. " +
            "A shape an earlier transfer added is written again either way.");
        // RS-10 (the owner, 2026-11-15): "Revert" made clear as the last run's; Restore… is the full reset to the original mesh.
        static readonly GUIContent RevertAllContent = new GUIContent("Revert Last Run",
            "Puts each listed renderer back on the mesh it used before the " +
            "last run. Restore…, on the bar, returns to the original meshes.");

        readonly Dictionary<string, bool> _open = new Dictionary<string, bool>();

        bool IsOpen(string card, bool fallback)
        {
            if (!_open.TryGetValue(card, out bool open)) _open[card] = open = EditorPrefs.GetBool(Prefs + card + "Open", fallback);
            return open;
        }

        void SetOpen(string card, bool open)
        {
            if (_open.TryGetValue(card, out bool was) && was == open) return;
            _open[card] = open;
            EditorPrefs.SetBool(Prefs + card + "Open", open);
        }

        bool Begin(string card, bool fallback, GUIContent title, string count, BaviGui.HeaderControls right = null)
        {
            // "failed" is a problem: the warning colour (a critic: it was grey as a count).
            bool open = BaviGui.BeginSection(IsOpen(card, fallback), title, count, right, null, count == "failed");
            SetOpen(card, open);
            return open;
        }

        // ── Meshes: the source, the root, the targets (as in Weight Transfer) ──

        void DrawMeshesCard()
        {
            // 2.1.0, eleventh round (the owner: no counts in headers, "we do not need more clutter"): the title only.
            bool open = Begin("Meshes", true, MeshesTitle, null, (ref RowCutter r) =>
            {
                if (BaviGui.RowMenuButton(r.Right(18f), "Find the target meshes again, or open these meshes in Weight Transfer"))
                    ObjectRowMenus.ShowMeshesCard(_targetRoot != null ? FindTargetsAgain : (System.Action)null,
                        typeof(ShapeTransferWindow), _sourceRenderer, _targetRoot);
                // The tutorial again, where everyone looks first (the owner, 2026-11-21: the "?" in the tab row is "rather
                // hidden to most users"); not while it runs.
                if (!_tutorial.Running)
                {
                    r.Right(BaviGui.Gap);
                    Rect walk = BaviGui.Middle(r.Right(BaviGui.Fit(EditorStyles.miniButton, HelpCard.WalkContent.text, 16f)), BaviGui.LineHeight);
                    if (GUI.Button(walk, BaviGui.Tip(walk, HelpCard.WalkContent), EditorStyles.miniButton)) Tutorial.Restart(Help);
                }
            });
            if (open)
            {
                float column = EditorGUIUtility.labelWidth;
                var source = (SkinnedMeshRenderer)BaviGui.ObjectRow(SourceContent, column, _sourceRenderer, typeof(SkinnedMeshRenderer),
                    () => ObjectRowMenus.ShowSource(_sourceRenderer, SetSource));
                _tutorial.MarkLast("source");
                _tutorial.Note("source");
                if (source != _sourceRenderer) SetSource(source);
                BaviGui.ProblemLine(column, SourceProblem());

                var root = (GameObject)BaviGui.ObjectRow(TargetRootContent, column, _targetRoot, typeof(GameObject),
                    () => ObjectRowMenus.ShowRoot(_targetRoot, _sourceRenderer, SetRoot, FindTargetsAgain));
                _tutorial.MarkLast("root");
                _tutorial.Note("root");
                if (root != _targetRoot) SetRoot(root);

                if (_targetRoot != null)
                {
                    EditorGUILayout.Space(2f);
                    EditorGUILayout.BeginVertical();
                    bool targetsChanged = _targetList.Draw(_discoveredTargets);
                    EditorGUILayout.EndVertical();
                    if (targetsChanged)
                    {
                        _shapesOnTargets = null;
                        ClearNotice();
                    }
                    // The mask says which vertices of the targets are written: it belongs with them (2.0.97; it was in Output).
                    DrawMaskRows();
                }
                _tutorial.Note("active", above: true);
                EditorGUILayout.BeginVertical();
                DrawActiveShapes();
                EditorGUILayout.EndVertical();
                _tutorial.MarkLast("active");
            }
            BaviGui.EndSection(open);
        }

        /// <summary>
        /// Active shapes (2.1.0, Docs/43): the source's and the targets' shapes on while the transfer measures, under the
        /// targets, as in the component and Weight Transfer.
        /// </summary>
        void DrawActiveShapes()
        {
            SerializedProperty heldProp = Find("heldShapes"), targetProp = Find("targetActiveShapes");
            List<BlendShapeActivation> held = ActiveShapesBox.ReadSource(heldProp);
            List<TargetShapeActivation> targetRows = ActiveShapesBox.ReadTargets(targetProp);
            var targets = new List<SkinnedMeshRenderer>();
            foreach (TargetInfo t in EnabledTargets()) if (t.Renderer != null) targets.Add(t.Renderer);
            var transferred = new HashSet<string>();
            foreach (string name in _shapeNames)
                if (_tickedShapes.Contains(name) && !IsInverted(name) && (activeFromScene || !IsHeld(name))) transferred.Add(name);
            SerializedProperty fromScene = Find("activeFromScene");
            if (_activeBox.Draw(_targetRoot != null ? _targetRoot.transform : null, _sourceRenderer, targets, held, targetRows, transferred,
                    ShapeTransferComponentInspector.HeldTip, ActiveShapesBox.LaterFor(heldProp, targetProp), null,
                    fromScene.boolValue, on =>
                    {
                        fromScene.boolValue = on;
                        So.ApplyModifiedPropertiesWithoutUndo();
                        _activePass = -1;
                        ClearNotice();
                    }, Find("shrinkByName").boolValue, Find("shrinkByShape").boolValue, (byName, byShape) =>
                    {
                        Find("shrinkByName").boolValue = byName;
                        Find("shrinkByShape").boolValue = byShape;
                        So.ApplyModifiedPropertiesWithoutUndo();
                        _activePass = -1;
                        ClearNotice();
                    }))
            {
                ActiveShapesBox.WriteSource(heldProp, held);
                ActiveShapesBox.WriteTargets(targetProp, targetRows);
                // Into the fields now: the Shapes card and the viewer, drawn later in this pass, read them (a review).
                So.ApplyModifiedPropertiesWithoutUndo();
                ClearNotice();
            }
        }

        void DrawMaskRows()
        {
            SerializedProperty nameProp = Find("maskName"), invertProp = Find("maskInvert"), skipProp = Find("maskSkipMissing");
            string name = nameProp.stringValue;
            bool invert = invertProp.boolValue, skip = skipProp.boolValue;
            if (TransferMaskPicker.Draw(_maskCatalog, ref name, ref invert, ref skip, RefreshMaskCatalog, EditorGUIUtility.labelWidth))
            {
                nameProp.stringValue = name ?? string.Empty;
                invertProp.boolValue = invert;
                skipProp.boolValue = skip;
            }
        }

        void SetSource(SkinnedMeshRenderer source)
        {
            _sourceRenderer = source;
            RefreshBlendShapes();
            RefreshTargets();
            ClearNotice();
            Repaint();
        }

        void SetRoot(GameObject root)
        {
            _targetRoot = root;
            RefreshTargets();
            ClearNotice();
            Repaint();
        }

        void FindTargetsAgain()
        {
            RefreshTargets();
            Repaint();
        }

        /// <summary>Why the source cannot be used, or null. A source without shapes is said once, by the Shapes list.</summary>
        string SourceProblem()
        {
            if (_sourceRenderer == null) return null;
            if (_sourceRenderer.sharedMesh == null) return "This renderer has no mesh.";
            if (EditSessionLock.IsLocked(_sourceRenderer)) return "Open in the Mesh Editor. Finish that session before transferring.";
            return null;
        }

        // ── Shapes ──

        void DrawShapesCard()
        {
            int total = _shapeNames.Length;
            // 2.1.0, eleventh round (the owner: no counts in headers, "we do not need more clutter"): the title only.
            bool open = Begin("Shapes", true, ShapesTitle, null);
            if (open)
            {
                var onTargets = ShapesOnTargets();

                _shapeList.Searchable = total > 6;
                _shapeList.EmptyText = _sourceRenderer == null ? "Pick a source renderer above." : "The source renderer has no shapes.";
                _shapeList.SearchRowRight = total == 0 ? null : (ref RowCutter r) =>
                {
                    if (GUI.Button(BaviGui.Middle(r.Right(44f), BaviGui.LineHeight), new GUIContent("None", "Untick every shape listed"), EditorStyles.miniButton))
                        SetShown(false);
                    if (GUI.Button(BaviGui.Middle(r.Right(36f), BaviGui.LineHeight), new GUIContent("All", "Tick every shape listed except shrink keys"), EditorStyles.miniButton))
                        SetShown(true);
                };
                _shapeList.OnSpace = rows => SetShapes(rows, !AllTicked(rows));
                _tutorial.Note("shapes", above: true);
                EditorGUILayout.BeginVertical();
                _shapeList.Draw(total,
                    (i, text) => _shapeNames[i].IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0,
                    (r, i) =>
                    {
                        string name = _shapeNames[i];
                        bool ticked = _tickedShapes.Contains(name);
                        // A target that has this shape already: it is replaced there, or skipped (Replace existing shapes, below).
                        onTargets.TryGetValue(name, out int existing);
                        // 2.1.0: an active source shape is not transferred: the row says so before anything else. A shrink key
                        // is transferred when ticked (2026-11-24): ticked, the targets' note comes first, as for any shape.
                        string blocked = BlockedNote(name);
                        string existingNote = existing == 0 ? null : (overrideExistingBlendshapes ? "replaced on " : "skipped on ") +
                                                                    (existing == 1 ? "1 target" : $"{existing} targets");
                        bool shrinkRow = blocked == "shrink key";
                        if (shrinkRow && ticked && existingNote != null) blocked = null;
                        string note = blocked ?? existingNote;
                        string rowTip = IsInverted(name) ? InvertedTip(name, InvertedWeight(name), InvertedFromActive(name))
                            : blocked == "active" && InvertedFromActive(name) ? ActiveTip(name, InvertedWeight(name))
                            : shrinkRow ? ShrinkKeyTip : name;
                        bool now = FixedList.ToggleRow(r, ticked, name, note, () => ShowShapeMenu(name, i), tooltip: rowTip,
                            noteIsWarning: blocked == null && existing > 0 && ticked && !overrideExistingBlendshapes, list: _shapeList, index: i);
                        if (now != ticked) SetShapes(_shapeList.RowsFor(i), now);
                    });
                EditorGUILayout.EndVertical();
                _tutorial.MarkLast("shapes");
                // Beside the rows' "replaced / skipped on N targets" notes it decides (2.0.97; it was in Output).
                SettingRows.SwitchRow(Find("overrideExistingBlendshapes"), ReplaceContent);
            }
            BaviGui.EndSection(open);
        }

        bool AllTicked(List<int> rows)
        {
            foreach (int i in rows) if (!_tickedShapes.Contains(_shapeNames[i])) return false;
            return true;
        }

        void SetShapes(List<int> rows, bool on)
        {
            foreach (int i in rows)
                if (on) _tickedShapes.Add(_shapeNames[i]); else _tickedShapes.Remove(_shapeNames[i]);
            ClearNotice();
            Repaint();
        }

        void SetShown(bool on)
        {
            // All leaves shrink keys out (2026-11-24): they are transferred when ticked one by one, for stockings, say.
            foreach (int i in _shapeList.Shown)
                if (!on) _tickedShapes.Remove(_shapeNames[i]);
                else if (!IsShrinkKey(_shapeNames[i])) _tickedShapes.Add(_shapeNames[i]);
            ClearNotice();
        }

        /// <summary>The Shapes rows' ⋮ item (the window's and the component's).</summary>
        internal const string TransferInvertedItem = "Transfer Inverted";

        void ShowShapeMenu(string name, int index)
        {
            var menu = new GenericMenu();
            _shapeList.AddSelectionTicks(menu, index, "Shapes", SetShapes);
            // 2.1.0, eleventh round: hand this shape to the avatar's component with its toggle through Copy to Component, so
            // the upload runs this window's settings (Shape Toggle Setup made a group with its own, and dropped what was tuned here).
            var toggleItem = new GUIContent("Copy to Component With a Toggle…");
            if (_sourceRenderer != null) menu.AddItem(toggleItem, false, () => OpenCopyToComponent(name));
            else menu.AddDisabledItem(toggleItem);
            // Transfer Inverted (2026-11-21, the owner): the shape on while measuring, and name + "_inverted" written instead,
            // which at 100 takes the clothing back to the body with the shape at 0 (an outfit made for heels, made flat).
            menu.AddSeparator(string.Empty);
            bool inverted = _invertedShapes.Contains(name);
            if (IsShrinkKey(name))
                menu.AddDisabledItem(new GUIContent(TransferInvertedItem + "  (a shrink key)"), false);
            else
                menu.AddItem(new GUIContent(TransferInvertedItem), inverted, () =>
                {
                    if (inverted) _invertedShapes.Remove(name);
                    else
                    {
                        _invertedShapes.Add(name);
                        _tickedShapes.Add(name);
                    }
                    _shapesOnTargets = null;
                    ClearNotice();
                    Repaint();
                });
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Tick Only This"), false, () => { _tickedShapes.Clear(); _tickedShapes.Add(name); ClearNotice(); Repaint(); });
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("Tick All"), false, () => { foreach (string n in _shapeNames) _tickedShapes.Add(n); ClearNotice(); Repaint(); });
            menu.AddItem(new GUIContent("Untick All"), false, () => { _tickedShapes.Clear(); ClearNotice(); Repaint(); });
            menu.ShowAsContext();
        }

        // ── Matching ──

        void DrawMatchingCard()
        {
            bool open = Begin("Matching", true, MatchingTitle, null);
            if (open)
            {
                ShapeTransferSettingsDrawer.Method(Find);
                bool surface = Find("transferMethod").intValue == (int)TransferMethod.SurfaceProjection;
                ShapeTransferSettingsDrawer.WeightMatching(Find, surface, _sourceRenderer != null ? _sourceRenderer.bones : null, _boneList);
                if (BaviGui.BeginBox(PositionsTitle, openByDefault: false)) ShapeTransferSettingsDrawer.Positions(Find);
                BaviGui.EndGroup();
                ShapeTransferSettingsDrawer.OutfitAsOneMesh(Find);
            }
            BaviGui.EndSection(open);
        }

        // ── Smoothing ──

        void DrawSmoothingCard()
        {
            bool open = Begin("Smoothing", true, SmoothingTitle, null);
            if (open)
            {
                ShapeTransferSettingsDrawer.Smoothing(Find);
                ShapeTransferSettingsDrawer.Penetration(Find);
                ShapeTransferSettingsDrawer.Limits(Find);   // 2.1.0, the owner: under Correct penetration
            }
            BaviGui.EndSection(open);
        }

        // ── Output: what is written, where ──

        internal static readonly GUIContent SettingsHeading = new GUIContent("Settings", "How the transfer matches and smooths: the same settings each group of the component has");
        internal static readonly GUIContent ResultHeading = new GUIContent("Result", "What is written, where, and what the last run wrote");

        void DrawOutputCard()
        {
            bool open = Begin("Output", true, OutputTitle, null);
            if (open)
            {
                ShapeTransferSettingsDrawer.SkipEmpty(Find);
                ShapeTransferSettingsDrawer.Normals(Find);
                ShapeTransferSettingsDrawer.Folder(Find);
            }
            BaviGui.EndSection(open);
        }

        // ── Last run ──

        void DrawLastRunCard()
        {
            if (_assetMappings.Count == 0 && _lastFailures.Count == 0) return;
            _assetMappings.RemoveAll(m => m == null || m.Renderer == null);
            // 2.1.0, eleventh round (the owner: no counts in headers, "we do not need more clutter"): the title only. A failure is said in a word.
            string summary = _lastFailures.Count > 0 ? "failed" : null;
            bool revertAll = false;
            bool open = Begin("LastRun", false, LastRunTitle, summary, (ref RowCutter r) =>
            {
                if (_assetMappings.Count == 0) return;
                Rect b = r.Right(BaviGui.Fit(EditorStyles.miniButton, RevertAllContent.text, 12f));
                // Greyed when no renderer shows what the run wrote any more (a Restore, 2.1.0): there is nothing to revert.
                using (new EditorGUI.DisabledScope(!_assetMappings.Exists(OnShow)))
                    if (GUI.Button(BaviGui.Middle(b, BaviGui.LineHeight), RevertAllContent, EditorStyles.miniButton)) revertAll = true;
            });
            if (open)
            {
                foreach (string failure in _lastFailures) FailureLine(failure);
                if (_assetMappings.Count > 0)
                {
                    if (_lastFailures.Count > 0) EditorGUILayout.Space(2f);
                    _resultList.Draw(_assetMappings.Count, null, (r, i) =>
                    {
                        MeshAssetMapping m = _assetMappings[i];
                        BaviGui.DrawRowBackground(r, false);
                        var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
                        Rect menu = row.Right(18f);
                        string file = string.IsNullOrEmpty(m.GeneratedAssetPath) ? string.Empty : System.IO.Path.GetFileNameWithoutExtension(m.GeneratedAssetPath);
                        Rect note = row.Right(Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, file, 2f), row.Width * 0.4f));
                        // Dimmed when the renderer no longer shows what the run wrote (a Restore, an Undo; 2.1.0): the record stays.
                        bool gone = !OnShow(m);
                        string rowName = m.Renderer != null ? m.Renderer.name : "(missing)";
                        BaviGui.FittedLabel(BaviGui.Middle(row.Rest, BaviGui.LineHeight), rowName, gone ? DimRowName : BaviGui.RowNameStyle,
                            gone ? rowName + ": no longer shown; the renderer now uses another mesh (after a Restore or an Undo)" : rowName);
                        BaviGui.FittedLabel(BaviGui.Middle(note, BaviGui.LineHeight), file, BaviGui.DimMiniRightStyle, m.GeneratedAssetPath);
                        if (BaviGui.RowMenuButton(menu)) ShowResultMenu(m);
                    });
                }
            }
            BaviGui.EndSection(open);
            if (revertAll) RevertAll();
        }

        static GUIStyle _dimRowName;
        static GUIStyle DimRowName => _dimRowName ??= new GUIStyle(BaviGui.RowNameStyle) { normal = { textColor = BaviGui.DimText } };

        static void FailureLine(string text) =>
            EditorGUILayout.LabelField(text, BaviGui.Tinted(BaviGui.WrappedDimMiniStyle, BaviGui.ErrorText));

        void ShowResultMenu(MeshAssetMapping mapping) =>
            ObjectRowMenus.ShowWrittenMesh(mapping.Renderer, mapping.GeneratedMesh, () =>
            {
                bool shown = OnShow(mapping);
                BlendShapeWriter.Revert(mapping);
                _assetMappings.Remove(mapping);
                if (shown) _applied = null;   // part of it is gone: Apply writes it again (a row no longer on show changes nothing)
                RefreshTargets();
                Repaint();
            });

        // ── The bar at the foot ──


        /// <summary>The bar at the foot: the shared run bar (Weight Transfer draws the same).</summary>
        void DrawBottomBar(Rect r) => DrawGenerateBar(r);
    }
}
