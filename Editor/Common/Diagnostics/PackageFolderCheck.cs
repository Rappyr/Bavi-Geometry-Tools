using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// A PACKAGE PLACE UNITY 6 CANNOT READ (U6-3, the Unity 6 review, 2026-11-19; the cause found 2026-11-20). Unity 6000.0
    /// links no script of a package added from disk (a <c>file:</c> package) to its class when the package's folder path
    /// begins with the project folder's path as text: the project <c>Z:\Avatars\Milltina</c> and the package
    /// <c>Z:\Avatars\Milltina-tools\Bavi-Geometry</c>. Nothing says so:
    ///
    /// | What breaks | How it shows |
    /// |---|---|
    /// | Every stored format that is a Unity object: the lineage, the vertex groups (masks), the weld and polygon records | "No script asset for MeshWeld"; none can be saved or read (163 tests failed) |
    /// | The Advanced Shape Transfer component | Its script is missing on the avatar |
    ///
    /// Measured in 6000.0.67f1 (`_verification/unity6`): the same files linked from a path that does not begin with the
    /// project's work, under any folder name, and so does a package inside the project (Packages/, as the VRChat Creator
    /// Companion installs it). The review first blamed the folder name; a folder named as the package happened to sit
    /// elsewhere. Unity 2022 links them in every case. The package never moves the user's files, so it checks the symptom
    /// once per editor session and says how to fix it in the Console.
    /// </summary>
    [InitializeOnLoad]
    internal static class PackageFolderCheck
    {
        const string SaidKey = "BaviGeometry.PackageFolderCheck.Said";

        static PackageFolderCheck()
        {
            EditorApplication.delayCall += () =>
            {
                string problem = Problem();
                if (problem == null || SessionState.GetBool(SaidKey, false)) return;
                SessionState.SetBool(SaidKey, true);
                Debug.LogError(problem);
            };
        }

        /// <summary>The Console line for this install, or null when Unity links the package's scripts (or it is not a package).</summary>
        internal static string Problem()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MeshWeld).Assembly);
            if (info == null || string.IsNullOrEmpty(info.resolvedPath)) return null;
            string project = Path.GetDirectoryName(Application.dataPath);
            return Problem(info.name, info.resolvedPath, project, ScriptLinked(info.assetPath, typeof(MeshWeld)));
        }

        /// <summary>
        /// The Console line for package <paramref name="packageName"/> in <paramref name="packagePath"/>, in the project at
        /// <paramref name="projectPath"/>; null when its scripts are linked (<paramref name="linked"/> true, or not known).
        /// </summary>
        internal static string Problem(string packageName, string packagePath, string projectPath, bool? linked)
        {
            if (linked != false) return null;
            const string Broken = "Lineage, masks, weld and polygon records cannot be saved or read, and the Advanced Shape " +
                                  "Transfer component's script is missing.";
            string intoProject = $"Packages/{packageName} (as the VRChat Creator Companion installs it)";
            if (BeginsWithProjectPath(packagePath, projectPath))
                return $"[Bavi-Geometry] Unity cannot link this package's scripts to their classes. Unity 6 does not, for a " +
                       $"package added from disk whose folder path begins with the project's path ('{packagePath}' begins " +
                       $"with '{projectPath}'). {Broken} Move the package to {intoProject}, or to a folder whose path does " +
                       $"not begin with the project's, then restart Unity.";
            return $"[Bavi-Geometry] Unity cannot link this package's scripts to their classes (the package in " +
                   $"'{packagePath}'). {Broken} Install it again in {intoProject}, then restart Unity.";
        }

        /// <summary>
        /// Whether <paramref name="packagePath"/> begins with <paramref name="projectPath"/> as text but lies outside the
        /// project (<c>…\Milltina-tools\…</c> for <c>…\Milltina</c>): the place Unity 6 cannot read.
        /// </summary>
        internal static bool BeginsWithProjectPath(string packagePath, string projectPath)
        {
            if (string.IsNullOrEmpty(packagePath) || string.IsNullOrEmpty(projectPath)) return false;
            string package = packagePath.Replace('\\', '/').TrimEnd('/');
            string project = projectPath.Replace('\\', '/').TrimEnd('/');
            return package.Length > project.Length && package.StartsWith(project, StringComparison.OrdinalIgnoreCase)
                   && package[project.Length] != '/';
        }

        /// <summary>Whether Unity links the script of <paramref name="type"/> in the package at <paramref name="assetPath"/> to it; null when its script is not found.</summary>
        internal static bool? ScriptLinked(string assetPath, Type type)
        {
            foreach (string guid in AssetDatabase.FindAssets(type.Name + " t:MonoScript", new[] { assetPath }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) != type.Name) continue;
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (script == null) continue;
                return script.GetClass() == type;
            }
            return null;
        }
    }
}
