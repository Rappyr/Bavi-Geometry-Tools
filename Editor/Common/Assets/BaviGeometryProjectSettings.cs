using UnityEditor;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The package's settings that belong to the PROJECT, not to the machine: stored in
    /// <c>ProjectSettings/BaviGeometrySettings.asset</c>, so they travel with the project (and its
    /// version control) and one project's choice never changes another's. Read and written only
    /// through the public helpers (<see cref="MeshOutputFolder"/>).
    ///
    /// | Field | What |
    /// |---|---|
    /// | <see cref="MeshOutputFolder"/> | Where new meshes go: a folder under Assets, or "" for Bavi-Generated beside each model (since 2.0.92; until then "" meant next to the mesh being saved) |
    /// | <see cref="OutputFolderMigrated"/> | The machine-wide preference this replaced was read once, into this project |
    /// | <see cref="LayoutVersion"/> | 1: the value is in the 2.0.92 layout (Docs/36); 0: read it once through <c>MeshOutputFolder.MigrateLayout</c> |
    /// </summary>
    [FilePath("ProjectSettings/BaviGeometrySettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class BaviGeometryProjectSettings : ScriptableSingleton<BaviGeometryProjectSettings>
    {
        [SerializeField] string _meshOutputFolder = "";
        [SerializeField] bool _outputFolderMigrated;
        [SerializeField] int _layoutVersion;

        internal string MeshOutputFolder
        {
            get => _meshOutputFolder ?? "";
            set => _meshOutputFolder = value ?? "";
        }

        internal bool OutputFolderMigrated
        {
            get => _outputFolderMigrated;
            set => _outputFolderMigrated = value;
        }

        internal int LayoutVersion
        {
            get => _layoutVersion;
            set => _layoutVersion = value;
        }

        internal void SaveNow() => Save(true);
    }
}
