namespace BaviGeometry.Common
{
    /// <summary>
    /// EVERY MENU PATH THE PACKAGE ADDS, IN ONE TABLE (2.0.90, the owner: "Clean-up/Review the
    /// Tools>Bavi menu for bloat/navigation confusion"). Each MenuItem attribute reads its path and
    /// priority from here, so the tree is reviewed in one place and a path typed twice (an
    /// <c>ExecuteMenuItem</c> call) cannot drift from its item.
    ///
    /// Unity draws a separator between two items whose priorities differ by more than 10, so the
    /// groups below are 20 apart and the items inside a group 1 apart.
    ///
    /// | Path | Priority | Opens |
    /// |---|---|---|
    /// | Tools ▸ Bavi-Geometry ▸ Guide | 80 | The Bavi-Geometry Guide: which tool for what you want to do (2.0.103 as Start Here; renamed in 2.0.105); opened once by itself after install |
    /// | ───── | | |
    /// | Tools ▸ Bavi-Geometry ▸ Mesh Editor | 100 | The Mesh Editor window |
    /// | Mesh Editor Shortcuts | 101 | The shortcut list and rebinding |
    /// | ───── | | |
    /// | Advanced Shape Transfer, Simple Shape Transfer, Weight Transfer, Shape Toggle Setup | 120-123 | The transfer windows; the shape toggle setup (2.0.97) |
    /// | ───── | | |
    /// | Export to Blender | 140 | The export window |
    /// | ───── | | |
    /// | Diagnostics ▸ Relink Vertex Groups… | 201 | A tool a user may need (Distance Visualizer, 200, removed in 2.1.0: the viewers show distances) |
    /// | ───── | | |
    /// | Diagnostics ▸ Measure Repaint Cost | 220 | A measurement for support |
    /// | ───── | | |
    /// | Diagnostics ▸ Open Run Logs Folder, Write Run Logs, Verbose Console Logs, Show Version, Copy Version | 240-244 | Support information |
    /// | GameObject ▸ Bavi-Geometry ▸ Join Meshes… | 49 | |
    /// | (Skinned Mesh Renderer ⋮) ▸ Bavi-Geometry ▸ Export, Import Shape Values, Reset All Shape Weights, Shape Toggle Setup… | | |
    /// | Add Component ▸ Bavi-Geometry ▸ Advanced Shape Transfer | | The on-build component |
    ///
    /// Until 2.0.90 the root was Tools ▸ Bavi ▸ Geometry, with Transfer ▸, Run Logs ▸ and Debug ▸
    /// submenus. The experimental parts (the bakes; Debug ▸ Symmetry Prototype, removed in 2.0.91) moved to the
    /// Bavi-Geometry-Experimental package, which the release does not ship.
    /// </summary>
    public static class BaviMenu
    {
        public const string Root = "Tools/Bavi-Geometry/";
        public const string Diagnostics = Root + "Diagnostics/";

        /// <summary>The Bavi-Geometry Guide (2.0.105; "Start Here" before: the owner found it too vague to say it is Bavi-Geometry's guide).</summary>
        public const string Guide = Root + "Guide";
        public const int GuidePriority = 80;

        public const string MeshEditor = Root + "Mesh Editor";
        public const int MeshEditorPriority = 100;
        public const string MeshEditorShortcuts = Root + "Mesh Editor Shortcuts";
        public const int MeshEditorShortcutsPriority = 101;

        public const string AdvancedShapeTransfer = Root + "Advanced Shape Transfer";
        public const int AdvancedShapeTransferPriority = 120;
        public const string SimpleShapeTransfer = Root + "Simple Shape Transfer";
        public const int SimpleShapeTransferPriority = 121;
        public const string WeightTransfer = Root + "Weight Transfer";
        public const int WeightTransferPriority = 122;
        public const string ShapeToggleSetup = Root + "Shape Toggle Setup";
        public const int ShapeToggleSetupPriority = 123;

        public const string ExportToBlender = Root + "Export to Blender";
        public const int ExportToBlenderPriority = 140;

        public const string RelinkVertexGroups = Diagnostics + "Relink Vertex Groups…";
        public const int RelinkVertexGroupsPriority = 201;

        public const string MeasureRepaintCost = Diagnostics + "Measure Repaint Cost (next 150 repaints)";
        public const int MeasureRepaintCostPriority = 220;

        public const string OpenRunLogsFolder = Diagnostics + "Open Run Logs Folder";
        public const int OpenRunLogsFolderPriority = 240;
        public const string WriteRunLogs = Diagnostics + "Write Run Logs";
        public const int WriteRunLogsPriority = 241;
        public const string VerboseConsoleLogs = Diagnostics + "Verbose Console Logs";
        public const int VerboseConsoleLogsPriority = 242;
        public const string ShowVersion = Diagnostics + "Show Version";
        public const int ShowVersionPriority = 243;
        public const string CopyVersion = Diagnostics + "Copy Version";
        public const int CopyVersionPriority = 244;

        public const string JoinMeshes = "GameObject/Bavi-Geometry/Join Meshes…";
        public const int JoinMeshesPriority = 49;

        public const string ShapeValuesRoot = "CONTEXT/SkinnedMeshRenderer/Bavi-Geometry/";

        /// <summary>The Add Component path of the on-build Advanced Shape Transfer component.</summary>
        public const string AddComponentShapeTransfer = "Bavi-Geometry/Bavi Advanced Shape Transfer";

        /// <summary>The same component through Unity's Component menu: it adds it to the selected GameObject (the Guide, 2.0.103).</summary>
        public const string ComponentMenuShapeTransfer = "Component/" + AddComponentShapeTransfer;
    }
}
