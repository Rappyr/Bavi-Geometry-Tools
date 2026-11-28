using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Menu entries for the run logs and the version line (Tools ▸ Bavi-Geometry ▸ Diagnostics, the support block).
    /// Paths and priorities are in <see cref="BaviMenu"/>. Until 2.0.90 the first two sat in a Run Logs ▸ submenu.
    /// </summary>
    internal static class RunLogMenu
    {
        [MenuItem(BaviMenu.OpenRunLogsFolder, priority = BaviMenu.OpenRunLogsFolderPriority)]
        static void OpenFolder()
        {
            string folder = RunLog.RootFolder;
            System.IO.Directory.CreateDirectory(folder);
            EditorUtility.OpenWithDefaultApp(folder);
        }

        [MenuItem(BaviMenu.WriteRunLogs, priority = BaviMenu.WriteRunLogsPriority)]
        static void ToggleWriting()
        {
            RunLog.Enabled = !RunLog.Enabled;
            Debug.Log("[Bavi-Geometry] Run logs " + (RunLog.Enabled ? "on" : "off") + " (" + RunLog.RootFolder + ").");
        }

        [MenuItem(BaviMenu.WriteRunLogs, true)]
        static bool ToggleWritingValidate()
        {
            Menu.SetChecked(BaviMenu.WriteRunLogs, RunLog.Enabled);
            return true;
        }

        // 2.0.93: detail lines (timings, solver internals, one line per file) in the Console too (BaviLog).
        [MenuItem(BaviMenu.VerboseConsoleLogs, priority = BaviMenu.VerboseConsoleLogsPriority)]
        static void ToggleVerbose()
        {
            BaviLog.Verbose = !BaviLog.Verbose;
            Debug.Log("[Bavi-Geometry] Verbose Console logs " + (BaviLog.Verbose ? "on: every detail line shows here too." : "off: detail lines go to the run logs only."));
        }

        [MenuItem(BaviMenu.VerboseConsoleLogs, true)]
        static bool ToggleVerboseValidate()
        {
            Menu.SetChecked(BaviMenu.VerboseConsoleLogs, BaviLog.Verbose);
            return true;
        }

        [MenuItem(BaviMenu.ShowVersion, priority = BaviMenu.ShowVersionPriority)]
        static void ShowVersion()
        {
            Debug.Log("[Bavi-Geometry] " + BaviGeometryVersion.Describe());
        }

        [MenuItem(BaviMenu.CopyVersion, priority = BaviMenu.CopyVersionPriority)]
        static void CopyVersion()
        {
            string version = BaviGeometryVersion.Describe();
            EditorGUIUtility.systemCopyBuffer = version;
            Debug.Log("[Bavi-Geometry] Copied version: " + version);
        }
    }
}
