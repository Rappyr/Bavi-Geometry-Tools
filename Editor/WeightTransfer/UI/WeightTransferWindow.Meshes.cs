using BaviGeometry.Common;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.WeightTransfer
{
    /// <summary>
    /// The Meshes card: the source renderer, the target root (2.0.100: "Avatar root" before; the same name as Advanced Shape Transfer), and the meshes under the root (2.0.95: one card, as in
    /// Advanced Shape Transfer; the targets had a card of their own).
    ///
    ///     Meshes                                         4 of 5 meshes  ⋮
    ///     Source renderer  [Body (Skinned Mesh Renderer)      o]  ⋮
    ///     Target root      [Avatar                            o]  ⋮
    ///     [x] Shirt                                    208 vertices  ⋮
    ///
    /// A line under a field only when it cannot be used, in the warning colour (no mesh, no bones, open in the Mesh
    /// Editor); until 2.0.95 a grey line also said what was picked.
    /// </summary>
    public partial class WeightTransferWindow
    {
        static readonly GUIContent MeshesTitle = new GUIContent("Meshes",
            "The body the weights come from, and the avatar whose meshes receive them.");
        static readonly GUIContent SourceLabel = new GUIContent("Source renderer",
            "The skinned mesh renderer whose weights are copied: the body. It is never modified.");
        static readonly GUIContent TargetRootLabel = new GUIContent("Target root",
            "The root object whose meshes receive weights, usually the avatar. All skinned meshes under it except the source " +
            "appear below; ticked meshes are written (click one to view its bones), and unmatched bones keep their weights.");
        readonly Fold MeshesFold = new Fold("Meshes", true);

        TransferTargetList _targetListWidget;
        TransferTargetList TargetList => _targetListWidget ??= MakeTargetList();

        TransferTargetList MakeTargetList()
        {
            return new TransferTargetList(PrefPrefix + "TargetListLimit", 6)
            {
                ShowShapeCount = false,
                Problem = t => IsOpenInMeshEditor(t.Renderer) ? "open in the Mesh Editor" : null,
                Badge = t => _maskEntry != null && _maskEntry.Present.Contains(t.Renderer) ? "Mask" : null,
                // 2.0.95: clicking a name ticks it, as in Advanced Shape Transfer (it picked the Bones card's target);
                // that target is chosen on the Bones card or with ⋮ ▸ Show Its Bones, and keeps its selection band.
                ExtraMenu = (menu, t) =>
                {
                    menu.AddSeparator(string.Empty);
                    if (t.Renderer != null)
                        menu.AddItem(new GUIContent("Show Its Bones"), _pickedTarget == t.Renderer, () =>
                        {
                            PickTarget(t.Renderer);
                            BonesFold.Open = true;
                            Repaint();
                        });
                    Mesh mesh = t.Renderer != null ? t.Renderer.sharedMesh : null;
                    if (mesh != null && EditorUtility.IsPersistent(mesh))
                        menu.AddItem(new GUIContent("Show Mesh Asset"), false, () => EditorGUIUtility.PingObject(mesh));
                    else menu.AddDisabledItem(new GUIContent("Show Mesh Asset"));
                }
            };
        }

        static bool IsOpenInMeshEditor(SkinnedMeshRenderer renderer) =>
            renderer != null && (EditSessionLock.IsLocked(renderer) || EditSessionLock.IsLocked(renderer.sharedMesh));

        // ── Meshes ──

        void DrawMeshesCard()
        {
            float column = EditorGUIUtility.labelWidth;
            bool open = BaviGui.BeginSection(MeshesFold.Open, MeshesTitle, null, DrawMeshesHeaderMenu);   // no counts in headers (2.1.0, eleventh round)
            MeshesFold.Open = open;
            if (open)
            {
                var source = BaviGui.ObjectRow(SourceLabel, column, _sourceRenderer, typeof(SkinnedMeshRenderer),
                    () => ObjectRowMenus.ShowSource(_sourceRenderer, picked => { _sourceRenderer = picked; Repaint(); })) as SkinnedMeshRenderer;
                _tutorial.MarkLast("source");
                _tutorial.Note("source");
                if (source != _sourceRenderer)
                {
                    _sourceRenderer = source;
                    Repaint();
                }
                BaviGui.ProblemLine(column, SourceProblem());

                var root = BaviGui.ObjectRow(TargetRootLabel, column, _targetRoot, typeof(GameObject),
                    () => ObjectRowMenus.ShowRoot(_targetRoot, _sourceRenderer, picked => { _targetRoot = picked; Repaint(); }, FindTargetsAgain)) as GameObject;
                _tutorial.MarkLast("root");
                _tutorial.Note("root");
                if (root != _targetRoot)
                {
                    _targetRoot = root;
                    Repaint();
                }

                if (_targetRoot != null)
                {
                    EditorGUILayout.Space(2f);
                    TargetList.Picked = _pickedTarget;
                    if (TargetList.Draw(_discoveredTargets))
                    {
                        ClearNotice();
                        Repaint();
                    }
                    // The mask says which vertices of the targets are written: it belongs with them (2.0.97; it was in Output).
                    if (TransferMaskPicker.Draw(_maskCatalog, ref _maskName, ref _maskInvert, ref _maskSkipMissing, RefreshMaskCatalog, column))
                    {
                        _maskEntry = FindMaskEntry(_maskName);
                        Repaint();
                    }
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
        /// Active shapes (2.1.0, Docs/43), under the targets as in Advanced Shape Transfer: the source's and the targets'
        /// shapes on while the weights are matched.
        /// </summary>
        void DrawActiveShapes()
        {
            _heldShapes ??= new System.Collections.Generic.List<BlendShapeActivation>();
            _targetActive ??= new System.Collections.Generic.List<TargetShapeActivation>();
            var targets = new System.Collections.Generic.List<SkinnedMeshRenderer>();
            foreach (TargetInfo t in _discoveredTargets) if (t != null && t.Renderer != null && t.IsEnabled) targets.Add(t.Renderer);
            if (_activeBox.Draw(_targetRoot != null ? _targetRoot.transform : null, _sourceRenderer, targets, _heldShapes, _targetActive, null, HeldTip,
                    change =>
                    {
                        // After the pass (a menu, a pop-up): the window's own lists, then a repaint.
                        change(_heldShapes, _targetActive);
                        ClearNotice();
                        Repaint();
                    }, null, _activeFromScene, on =>
                    {
                        _activeFromScene = on;
                        ClearNotice();
                        Repaint();
                    }, _shrinkByName, _shrinkByShape, (byName, byShape) =>
                    {
                        _shrinkByName = byName;
                        _shrinkByShape = byShape;
                        ClearNotice();
                        Repaint();
                    }))
            {
                ClearNotice();
                Repaint();
            }
        }

        string SourceProblem()
        {
            if (_sourceRenderer == null) return null;
            if (_sourceRenderer.sharedMesh == null) return "This renderer has no mesh.";
            if (_sourceBoneCount == 0) return "This renderer has no bones, so it has no weights to copy.";
            if (IsOpenInMeshEditor(_sourceRenderer)) return "Open in the Mesh Editor. Finish that session before transferring.";
            return null;
        }

        static string MenuSafe(string name) => ObjectRowMenus.MenuSafe(name);

        void FindTargetsAgain()
        {
            Rediscover(refreshMasks: true);
            _bonesDirty = true;
            Repaint();
        }

        void DrawMeshesHeaderMenu(ref RowCutter row)
        {
            bool menu = BaviGui.RowMenuButton(row.Right(18f), "Find the target meshes again, or open these meshes in Advanced Shape Transfer");
            // The tutorial again, on the first card's header (the owner's pick, 2026-11-21); not while it runs.
            if (!_tutorial.Running)
            {
                row.Right(BaviGui.Gap);
                Rect walk = BaviGui.Middle(row.Right(BaviGui.Fit(EditorStyles.miniButton, HelpCard.WalkContent.text, 16f)), BaviGui.LineHeight);
                if (GUI.Button(walk, BaviGui.Tip(walk, HelpCard.WalkContent), EditorStyles.miniButton)) Tutorial.Restart(Help);
            }
            if (!menu) return;
            ObjectRowMenus.ShowMeshesCard(_targetRoot != null ? FindTargetsAgain : (System.Action)null,
                typeof(WeightTransferWindow), _sourceRenderer, _targetRoot);
        }
    }
}
