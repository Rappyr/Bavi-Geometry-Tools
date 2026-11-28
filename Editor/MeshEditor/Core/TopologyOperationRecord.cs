using System;
using BaviGeometry.Common;

namespace BaviGeometry.MeshEditor.Core
{
    /// <summary>
    /// One topology operation on one mesh, as the session remembers it until the mesh is next
    /// written (Docs/24): what the review's Geometry row says, what the version record's operation
    /// is, and what makes the mesh count as changed in every save gate (rule 9).
    ///
    /// The counts the user reads are faces (polygons where known, otherwise triangles) and welded
    /// vertices, the dots the Scene view shows and Blender's vertices. The split and triangle
    /// counts are kept for the run log.
    /// </summary>
    internal sealed class TopologyOperationRecord
    {
        /// <summary>The operation's name as the user knows it ("Delete Faces").</summary>
        public string Label;
        /// <summary>What the version record stores (Delete, Split, Separate, Join).</summary>
        public MeshOperation Operation;
        public DateTime Time;
        public int FacesBefore, FacesAfter;
        public int TrianglesBefore, TrianglesAfter;
        /// <summary>Split vertices, as Unity stores them.</summary>
        public int VerticesBefore, VerticesAfter;
        /// <summary>Welded vertices: one per point, what the user counts.</summary>
        public int WeldedBefore, WeldedAfter;
        /// <summary>For a mesh the operation made (Separate, Copy Selection to New Mesh): the name of the mesh it came from; otherwise null.</summary>
        public string PieceOf;
        /// <summary>For a Join result: the names of the meshes joined, the active one first; otherwise null.</summary>
        public string[] JoinedNames;
        /// <summary>Split Faces: the faces split from the rest (the piece that took the copies); 0 otherwise.</summary>
        public int FacesSplit;

        /// <summary>
        /// The save review's line (2.0.94; the owner: "Separate Selection" reads as "selected"): what
        /// happened to the faces in plain words. "2 faces and 1 vertex deleted", "8 faces split (16
        /// vertices copied)", "4 faces and 1 vertex separated off"; for a new mesh "separated from Shirt
        /// (4 faces, 9 vertices)", "duplicated from Shirt by material (…)", "joined from Shirt, Skirt (…)".
        /// The status bar keeps <see cref="Describe"/>.
        /// </summary>
        public string ReviewLine()
        {
            string size = $"({FacesAfter:N0} {Plural(FacesAfter, "face", "faces")}, {WeldedAfter:N0} {Plural(WeldedAfter, "vertex", "vertices")})";
            if (JoinedNames != null) return $"joined from {string.Join(", ", JoinedNames)} {size}";
            if (PieceOf != null) return $"{Verb} from {PieceOf}{How} {size}";
            int faces = FacesBefore - FacesAfter, vertices = WeldedBefore - WeldedAfter;
            switch (Operation)
            {
                case MeshOperation.Split:
                    int copied = WeldedAfter - WeldedBefore;
                    return $"{FacesSplit:N0} {Plural(FacesSplit, "face", "faces")} split ({copied:N0} {Plural(copied, "vertex", "vertices")} copied)";
                case MeshOperation.Separate:
                    return $"{FacesAndVertices(faces, vertices)} separated off";
                case MeshOperation.Delete:
                    return $"{FacesAndVertices(faces, vertices)} deleted";
                default:
                    return Describe();
            }
        }

        /// <summary>"separated" or "duplicated": what made a new mesh.</summary>
        internal string Verb => Label != null && Label.StartsWith("Duplicate", StringComparison.Ordinal) ? "duplicated" : "separated";

        /// <summary>" by material", " as a loose part", or "".</summary>
        string How => Label == null ? "" : Label.EndsWith("by Material", StringComparison.Ordinal) ? " by material"
            : Label.EndsWith("by Loose Parts", StringComparison.Ordinal) ? " as a loose part" : "";

        internal static string FacesAndVertices(int faces, int vertices) =>
            $"{faces:N0} {Plural(faces, "face", "faces")} and {vertices:N0} {Plural(vertices, "vertex", "vertices")}";

        /// <summary>
        /// The review's Geometry row: "Delete Faces -1,234 faces, -640 vertices" (a plain minus where
        /// the font has none); "Split Faces 96 vertices copied" (a split adds no face: its count is
        /// the rim's new vertices, the dots the user sees doubled).
        /// </summary>
        public string Describe()
        {
            int faces = FacesAfter - FacesBefore, vertices = WeldedAfter - WeldedBefore;
            if (JoinedNames != null)
                return $"{Label}: new mesh joined from {string.Join(", ", JoinedNames)}, {FacesAfter:N0} {Plural(FacesAfter, "face", "faces")}, {WeldedAfter:N0} {Plural(WeldedAfter, "vertex", "vertices")}";
            if (PieceOf != null)
                return $"{Label}: new mesh from {PieceOf}, {FacesAfter:N0} {Plural(FacesAfter, "face", "faces")}, {WeldedAfter:N0} {Plural(WeldedAfter, "vertex", "vertices")}";
            if (Operation == MeshOperation.Split && faces == 0)
                return $"{Label} {vertices:N0} {Plural(vertices, "vertex", "vertices")} copied";
            return $"{Label} {Signed(faces)} {Plural(faces, "face", "faces")}, {Signed(vertices)} {Plural(vertices, "vertex", "vertices")}";
        }

        /// <summary>What a Delete removed, for its status line: "1,204 faces and 640 vertices".</summary>
        public string DescribeRemoved()
        {
            int faces = FacesBefore - FacesAfter, vertices = WeldedBefore - WeldedAfter;
            return $"{faces:N0} {Plural(faces, "face", "faces")} and {vertices:N0} {Plural(vertices, "vertex", "vertices")}";
        }

        internal static string Plural(int value, string one, string many) => value == 1 || value == -1 ? one : many;

        static string Signed(int value) => value > 0 ? "+" + value.ToString("N0") : value < 0 ? "-" + (-value).ToString("N0") : "0";
    }
}
