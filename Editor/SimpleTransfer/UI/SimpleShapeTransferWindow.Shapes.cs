using BaviGeometry.Common;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.SimpleTransfer.UI
{
    /// <summary>
    /// The Shapes card (which source shapes to copy: the shared fixed-length list, as in Advanced Shape Transfer, and
    /// Clear existing shapes under it) and the Output card (what else is written, and where).
    /// </summary>
    public partial class SimpleShapeTransferWindow
    {
        static readonly GUIContent ShapesTitle = new GUIContent("Shapes", "The source's shapes to copy");
        static readonly GUIContent OutputTitle = new GUIContent("Output",
            "What else is written, and where the new mesh goes");
        static readonly GUIContent ClearContent = new GUIContent("Clear existing shapes",
            "Remove all existing shapes on the target before adding the copied ones. The review lists which shapes will be removed.");
        static readonly GUIContent BasisContent = new GUIContent("Add fit-to-source shape",
            "Add a shape, named in the field, that moves each matched target vertex onto its source vertex (measured after " +
            "the meshes are placed over each other, so an overall offset, scale or turn is left out).");
        static readonly GUIContent SaveFolderContent = new GUIContent("Save folder",
            "Where the new mesh file goes: this project's setting, shared with the Mesh Editor and the other transfers. A " +
            "target already saved keeps saving with its history.");
        const string ReplacesNote = "replaces";

        readonly FixedList _shapeList = new FixedList("BaviGeometry.SimpleTransfer.ShapeListLimit", 10);
        readonly List<string> _shapeNames = new List<string>();

        HashSet<string> _untickedCache;
        int _untickedCacheCount = -1;

        HashSet<string> Unticked
        {
            get
            {
                if (_untickedCache == null || _untickedCacheCount != _untickedShapes.Count)
                {
                    _untickedCache = new HashSet<string>(_untickedShapes);
                    _untickedCacheCount = _untickedShapes.Count;
                }
                return _untickedCache;
            }
        }

        bool IsTicked(string name) => !Unticked.Contains(name);

        void SetTicked(string name, bool ticked)
        {
            if (ticked) _untickedShapes.Remove(name);
            else if (!Unticked.Contains(name)) _untickedShapes.Add(name);
            _untickedCache = null;
        }

        List<int> TickedShapeIndices()
        {
            var list = new List<int>();
            var mesh = _source.IsUsable ? _source.Mesh : null;
            if (mesh == null) return list;
            for (int i = 0; i < mesh.blendShapeCount; i++)
                if (IsTicked(mesh.GetBlendShapeName(i))) list.Add(i);
            return list;
        }

        void DrawShapesCard()
        {
            var mesh = _source.IsUsable ? _source.Mesh : null;
            int total = mesh != null ? mesh.blendShapeCount : 0;
            // No count in the header (Docs/37, rule 5): the ticks show what is copied.
            bool open = BeginCard(ref _shapesOpen, ShapesTitle);
            if (open)
            {
                _shapeNames.Clear();
                for (int i = 0; i < total; i++) _shapeNames.Add(mesh.GetBlendShapeName(i));
                var targetNames = new HashSet<string>();
                var targetMesh = _target.IsUsable ? _target.Mesh : null;
                if (targetMesh != null)
                    for (int i = 0; i < targetMesh.blendShapeCount; i++) targetNames.Add(targetMesh.GetBlendShapeName(i));

                _shapeList.Searchable = total > 6;
                _shapeList.Filter = _shapeFilter ?? string.Empty;
                _shapeList.EmptyText = mesh == null ? "Pick a source above to list its shapes." : "The source has no shapes.";
                _shapeList.SearchRowRight = total == 0 ? null : (ref RowCutter r) =>
                {
                    if (GUI.Button(BaviGui.Middle(r.Right(44f), BaviGui.LineHeight), new GUIContent("None", "Untick every shape listed"), EditorStyles.miniButton))
                        SetShown(false);
                    if (GUI.Button(BaviGui.Middle(r.Right(36f), BaviGui.LineHeight), new GUIContent("All", "Tick every shape listed"), EditorStyles.miniButton))
                        SetShown(true);
                };
                _tutorial.Note("shapes", above: true);
                EditorGUILayout.BeginVertical();
                _shapeList.Draw(total,
                    (i, text) => _shapeNames[i].IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0,
                    (r, i) => DrawShapeRow(r, mesh, i, targetNames));
                EditorGUILayout.EndVertical();
                _tutorial.MarkLast("shapes");
                _shapeFilter = _shapeList.Filter;
                // Beside the list it changes (as Advanced Shape Transfer's Replace existing shapes): its rows say "replaces".
                EditorGUI.BeginChangeCheck();
                _clearExisting = SettingRows.SwitchRow(ClearContent, _clearExisting);
                if (EditorGUI.EndChangeCheck()) SyncPreviewShape();
            }
            EndCard(open);
        }

        void SetShown(bool ticked)
        {
            foreach (int i in _shapeList.Shown) SetTicked(_shapeNames[i], ticked);
        }

        /// <summary>
        /// A shape: its tick, its name (clicking it ticks too), a grey note when the copy replaces the target's shape of the
        /// same name or has several frames, the eye that shows it in the viewer (blue while shown) and its ⋮.
        /// </summary>
        void DrawShapeRow(Rect r, Mesh mesh, int index, HashSet<string> targetNames)
        {
            string name = _shapeNames[index];
            bool shown = name == _previewShapeName;
            BaviGui.DrawRowBackground(r, shown);
            var row = new RowCutter(new Rect(r.x + 4f, r.y, r.width - 8f, r.height));
            Rect tick = row.Left(16f);
            Rect menu = row.Right(18f);
            Rect eye = row.Right(BaviGui.EyeWidth);
            bool replaces = !_clearExisting && targetNames.Contains(name);
            int frames = mesh.GetBlendShapeFrameCount(index);
            // Only "replaces" is said on the row; frames are in the name's tooltip (a critic: grey that is always there).
            if (replaces)
            {
                float w = Mathf.Min(BaviGui.Fit(BaviGui.DimMiniRightStyle, ReplacesNote, 2f), row.Width * 0.45f);
                BaviGui.FittedLabel(BaviGui.Middle(row.Right(w), BaviGui.LineHeight), ReplacesNote, BaviGui.DimMiniRightStyle,
                    "The target has a shape of this name; the copy replaces it in place.");
            }

            bool ticked = IsTicked(name);
            bool now = GUI.Toggle(BaviGui.Middle(tick, 16f), ticked, GUIContent.none);
            BaviGui.FittedLabel(row.Rest, name, BaviGui.RowNameStyle, frames > 1 ? $"{name}\n{frames} frames: each is copied." : name);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && row.Rest.Contains(e.mousePosition))
            {
                now = !ticked;
                e.Use();
            }
            if (now != ticked) SetTicked(name, now);
            bool showNow = BaviGui.EyeToggle(eye, shown, "Show this shape in the viewer: both meshes move by it. Click again to stop.");
            if (showNow != shown)
            {
                if (showNow) PreviewShapeInViewer(name);
                else
                {
                    _previewShapeName = "";
                    SyncPreviewShape();
                }
            }
            if (BaviGui.RowMenuButton(menu)) ShowShapeMenu(mesh, name);
        }

        void PreviewShapeInViewer(string name)
        {
            _previewShapeName = name;
            SyncPreviewShape();
        }

        /// <summary>A shape's ⋮: the items of Advanced Shape Transfer's shape rows, and Show in Viewer.</summary>
        void ShowShapeMenu(Mesh mesh, string name)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Show in Viewer"), false, () => PreviewShapeInViewer(name));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Tick Only This"), false, () =>
            {
                for (int i = 0; i < mesh.blendShapeCount; i++) SetTicked(mesh.GetBlendShapeName(i), false);
                SetTicked(name, true);
                Repaint();
            });
            menu.AddItem(new GUIContent("Tick All"), false, () =>
            {
                for (int i = 0; i < mesh.blendShapeCount; i++) SetTicked(mesh.GetBlendShapeName(i), true);
                Repaint();
            });
            menu.AddItem(new GUIContent("Untick All"), false, () =>
            {
                for (int i = 0; i < mesh.blendShapeCount; i++) SetTicked(mesh.GetBlendShapeName(i), false);
                Repaint();
            });
            menu.ShowAsContext();
        }

        // ── Output ──

        /// <summary>
        /// What else is written, and where. 2.1.0: Shape strength and the Size and rotation box were removed (the owner:
        /// niche, and "strength" read apart from Advanced Shape Transfer's wording); shapes are copied as they are.
        /// </summary>
        void DrawTransferOptionsCard()
        {
            bool open = BeginCard(ref _transferOptionsOpen, OutputTitle);
            if (open)
            {
                RowCutter row = SettingRows.Row(BasisContent);
                _addBasisDifference = BaviGui.Switch(BaviGui.Middle(row.Left(BaviGui.SwitchWidth), BaviGui.LineHeight), _addBasisDifference, BasisContent.tooltip);
                using (new EditorGUI.DisabledScope(!_addBasisDifference))
                    _basisDifferenceName = EditorGUI.TextField(BaviGui.Middle(row.Rest, BaviGui.LineHeight), _basisDifferenceName);

                SettingRows.FolderRow(SaveFolderContent, MeshOutputFolder.Folder, folder =>
                {
                    if (!MeshOutputFolder.Set(folder, out string problem))
                        EditorUtility.DisplayDialog("Save Folder", "Pick a folder inside this project's Assets folder (" + problem + ").", "OK");
                    Repaint();
                });
            }
            EndCard(open);
        }
    }
}
