using System;
using System.Globalization;
using UnityEditor;

namespace BaviGeometry.Common
{
    /// <summary>
    /// WHERE A MESH'S POLYGONS CAME FROM: the FBX and the match that produced a polygon record
    /// (Docs/25). Kept with the record for the run log, the window and a later "Match again".
    /// It is never part of the identity check: a record fits a mesh by its triangles alone, so
    /// a version whose FBX was moved, changed or deleted keeps its polygons.
    ///
    /// | Field | What | Why |
    /// |---|---|---|
    /// | <see cref="FbxGuid"/> | The FBX's asset GUID | Finds the file again after a move or rename |
    /// | <see cref="FbxContentHash"/> | FNV-1a 64 of the FBX's bytes at match time | Tells whether the file changed since |
    /// | <see cref="ModelName"/>, <see cref="FbxModelId"/> | The model inside the FBX, by name and by FBX object id | Names can repeat in one file; the id cannot |
    /// | <see cref="Transform"/> | The file-to-Unity transform used, as text | Shows what the match assumed (axis flip, scale) |
    /// | <see cref="ImportSettings"/> | The importer settings that affect positions, as text | A re-import with other settings can move vertices |
    /// | <see cref="PolygonCount"/>, <see cref="TrianglesMatched"/>, <see cref="StandaloneTriangles"/> | The match's counts | The run log line |
    /// | <see cref="MatcherVersion"/> | The matcher's own version | Tells an old match from a new one after a fix |
    /// | <see cref="MatchedAtUtc"/> | When, UTC, ISO 8601 | |
    ///
    /// Empty fields are allowed: a record made another way (a later Delete or Separate carries
    /// its parent's source) fills what it knows.
    /// </summary>
    [Serializable]
    public sealed class PolygonSourceInfo
    {
        public string FbxGuid = "";
        public ulong FbxContentHash;
        public string ModelName = "";
        public long FbxModelId;
        public string Transform = "";
        public string ImportSettings = "";
        public int PolygonCount;
        public int TrianglesMatched;
        public int StandaloneTriangles;
        public int MatcherVersion;
        public string MatchedAtUtc = "";

        /// <summary>FNV-1a 64 of a file's bytes, as <see cref="FbxContentHash"/> stores it.</summary>
        public static ulong ContentHashOfFile(string path) => Fnv1a64.OfFile(path);

        /// <summary>A UTC time as <see cref="MatchedAtUtc"/> stores it: "2026-10-09T14:03:00Z".</summary>
        public static string FormatUtc(DateTime time) =>
            time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        /// <summary>One line for the run log: the FBX (by its current path when it still exists), the model and the counts.</summary>
        public string Describe()
        {
            string path = string.IsNullOrEmpty(FbxGuid) ? "" : AssetDatabase.GUIDToAssetPath(FbxGuid);
            string file = !string.IsNullOrEmpty(path) ? path
                : string.IsNullOrEmpty(FbxGuid) ? "no FBX recorded" : $"an FBX no longer in the project (GUID {FbxGuid})";
            var n = CultureInfo.InvariantCulture;
            return $"{file}, model '{ModelName}': {PolygonCount.ToString("N0", n)} polygons, " +
                   $"{TrianglesMatched.ToString("N0", n)} triangles matched, {StandaloneTriangles.ToString("N0", n)} standalone " +
                   $"(matcher {MatcherVersion}, {(string.IsNullOrEmpty(MatchedAtUtc) ? "date unknown" : MatchedAtUtc)})";
        }

        internal PolygonSourceInfo Copy() => (PolygonSourceInfo)MemberwiseClone();
    }
}
