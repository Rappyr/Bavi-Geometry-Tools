using System;
using System.Collections.Generic;
using BaviGeometry.Common;
using BaviGeometry.MeshEditor.Core;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    public partial class MeshEditorSession
    {
        // ── The meshes' polygons (Docs/25) ──
        //
        // At entry each mesh gets the polygons it was authored with, from the record kept with it
        // or from its FBX (Core/MeshPolygonSource.cs). Where neither gives them, the quads are
        // guessed from the triangles (Common/Geometry/QuadGuess.cs, Docs/29): for the session only,
        // never saved, shown by a tip at the bottom left that offers Use Triangles. The session's
        // faces are then built over the topology: polygons where known, triangles elsewhere; the
        // edges inside polygons become diagonals, which the wire hides and selection never takes. A
        // failure here never stops entry: the mesh keeps its triangles as faces, and the run log
        // says why.

        /// <summary>Resolve every mesh's polygons and build the session's faces. Called once at entry, after the topology.</summary>
        void ResolvePolygonsAtEntry()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var cache = new MeshPolygonSource.FileCache();
            var resolved = new Dictionary<Mesh, (PolygonData data, PolygonSourceInfo source, string description)>();
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                Mesh mesh = owner.SourceMesh;
                if (mesh == null) continue;
                if (!resolved.TryGetValue(mesh, out var entry))
                {
                    try
                    {
                        PolygonData data = MeshPolygonSource.Resolve(mesh, cache, out PolygonSourceInfo source, out string description);
                        entry = (data, source, description);
                    }
                    catch (Exception e)
                    {
                        entry = (null, null, $"reading its polygons failed: {e.GetType().Name}: {e.Message}");
                    }
                    resolved[mesh] = entry;
                }
                int triangles = EditSet.Data.OwnerTriangleOffsets[owner.Id + 1] - EditSet.Data.OwnerTriangleOffsets[owner.Id];
                owner.GuessReason = null;
                if (entry.data != null && entry.data.TriangleCount != triangles)
                {
                    owner.Polygons = null;
                    owner.PolygonSource = $"its polygons cover {entry.data.TriangleCount} triangles; the mesh has {triangles}";
                    owner.GuessReason = "its polygon record no longer fits its triangles";
                }
                else if (entry.data != null && GuessQuadsWhenUnknown && !HoldsQuads(entry.data))
                {
                    // A triangulated export: its source knows only triangles, so it is no reference for
                    // quads; the guess takes over (Docs/29), as for a mesh with no source at all.
                    owner.Polygons = null;
                    owner.PolygonSource = entry.description;
                    owner.GuessReason = "its source has only triangles (a triangulated export)";
                }
                else
                {
                    owner.Polygons = entry.data;
                    owner.PolygonSourceInfo = entry.source;
                    owner.PolygonSource = entry.description;
                }
                owner.PolygonsGuessed = false;
                string name = owner.Renderer != null ? owner.Renderer.name : mesh.name;
                Log?.Line($"Polygons of '{name}': {(owner.Polygons != null ? "" : "none; ")}{owner.PolygonSource}");
            }
            GuessMissingPolygons();
            ApplyGuessEverywhere();

            SessionFaces faces = EditSet.BuildFaces();
            Elements?.SetFaces(faces);
            _walks.Clear();
            PolygonSummary = $"Faces: {faces.PolygonFaceCount} polygons and {faces.FaceCount - faces.PolygonFaceCount} lone triangles; " +
                $"{faces.DiagonalCount} diagonals; FBX reading {cache.ReadMilliseconds:F0} ms; in all {clock.Elapsed.TotalMilliseconds:F0} ms";
            Log?.Line(PolygonSummary);
        }

        /// <summary>
        /// Every mesh with no polygons, unless the user chose triangles for it, gets guessed quads.
        /// Meshes that share one source mesh share one guess. A guess that fails leaves triangles.
        /// </summary>
        void GuessMissingPolygons()
        {
            if (!GuessQuadsWhenUnknown) return;
            var guessed = new Dictionary<Mesh, (PolygonData data, int quads)>();
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                if (owner.Polygons != null || owner.UseTriangles) continue;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string name = owner.Renderer != null ? owner.Renderer.name : owner.SourceMesh != null ? owner.SourceMesh.name : $"mesh {owner.Id}";
                try
                {
                    Mesh key = owner.WorkingMesh;
                    if (key == null || !guessed.TryGetValue(key, out var entry))
                    {
                        entry = (GuessFor(owner, out int quads), quads);
                        if (key != null) guessed[key] = entry;
                    }
                    if (entry.data == null || entry.quads == 0) { owner.PolygonSource = "no polygons known, and no quads among its triangles"; continue; }
                    owner.Polygons = entry.data;
                    owner.PolygonsGuessed = true;
                    owner.PolygonSourceInfo = null;
                    owner.PolygonSource = $"guessed from its triangles: {entry.quads:N0} quads ({owner.GuessReason ?? "no polygon record and no FBX to match"}; for this session only)";
                    Log?.Line($"Guessed quads of '{name}': {entry.quads:N0} quads from {entry.data.TriangleCount:N0} triangles: {clock.Elapsed.TotalMilliseconds:F0} ms ({QuadGuess.LastTimings})");
                }
                catch (Exception e)
                {
                    owner.Polygons = null;
                    owner.PolygonsGuessed = false;
                    Log?.Line($"Guessing the quads of '{name}' failed ({e.GetType().Name}: {e.Message}); it keeps its triangles");
                }
            }
        }

        /// <summary>
        /// Whether a polygon record knows its quads: at least 10 % of its triangles in polygons of four
        /// or more corners. Below that (a triangulated export with a few quads left) it is no reference
        /// for loops, and the quads are guessed instead. 1 % until 2026-11-26: the owner's LawlessLocker
        /// `socks` (1.8 %) and `shirt` (2.7 %) stayed triangles beside the guessed `inner`; over the 359
        /// meshes of the owner's run logs every author record used keeps 23.5 % or more (280 over 80 %).
        /// </summary>
        internal static bool HoldsQuads(PolygonData data)
        {
            int inLarger = 0;
            for (int t = 0; t < data.TriangleCount; t++)
            {
                int p = data.TrianglePolygon[t];
                if (p >= 0 && data.PolygonSize(p) >= 4) inLarger++;
            }
            return inLarger * 10 >= data.TriangleCount && inLarger > 0;
        }

        /// <summary>One mesh's guess, from its own triangles, weld, UV0, normals and material slots.</summary>
        static PolygonData GuessFor(MeshEditOwner owner, out int quads)
        {
            EditableMeshData data = owner.LocalData;
            Mesh mesh = owner.WorkingMesh;
            Vector2[] uv = mesh != null ? mesh.uv : null;
            Vector3[] normals = mesh != null ? mesh.normals : null;
            return QuadGuess.Guess(data.Triangles, data.Weld.OriginalToWelded, data.WeldedPositions, uv, normals,
                owner.TriangleMaterialSlots, out quads);
        }

        /// <summary>Guess quads where no polygons are known (always, for the user; the test run turns it off, Tests/Fixtures/TestRunSetup).</summary>
        internal static bool GuessQuadsWhenUnknown = true;

        /// <summary>
        /// DEBUG (View ▸ Debug ▸ Guess Quads on Every Mesh): the guess on every mesh, its author's polygons
        /// set aside, so the guess can be seen and compared where the truth is known. Kept for the editor's
        /// life; never changes what is saved.
        /// </summary>
        internal static bool GuessQuadsEverywhere { get; set; }

        /// <summary>Turn the debug mode on or off and rebuild the faces now.</summary>
        internal void SetGuessQuadsEverywhere(bool on)
        {
            if (GuessQuadsEverywhere == on && EditSet != null) { ApplyGuessEverywhere(); return; }
            GuessQuadsEverywhere = on;
            if (EditSet == null) return;
            ApplyGuessEverywhere();
            SessionFaces faces = EditSet.BuildFaces();
            Elements?.SetFaces(faces);
            _walks.Clear();
            AfterElementSelectionChanged();
            Log?.Line(on ? "Debug: quads guessed on every mesh" : "Debug: the authors' polygons back");
            UnityEditor.SceneView.RepaintAll();
        }

        /// <summary>
        /// Bring every mesh in line with <see cref="GuessQuadsEverywhere"/>: on, a mesh with its
        /// author's polygons shows a guess, the author's set aside, and its source says how many of the
        /// author's quads the guess got right; off, the author's come back.
        /// </summary>
        void ApplyGuessEverywhere()
        {
            if (EditSet == null) return;
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                if (!GuessQuadsEverywhere)
                {
                    if (owner.AuthorPolygons == null) continue;
                    owner.Polygons = owner.AuthorPolygons;
                    owner.PolygonSource = owner.AuthorPolygonSource;
                    owner.PolygonSourceInfo = owner.AuthorPolygonSourceInfo;
                    owner.PolygonsGuessed = false;
                    owner.AuthorPolygons = null;
                    owner.AuthorPolygonSource = null;
                    owner.AuthorPolygonSourceInfo = null;
                    continue;
                }
                if (owner.AuthorPolygons != null || owner.Polygons == null || owner.PolygonsGuessed) continue;
                string name = owner.Renderer != null ? owner.Renderer.name : $"mesh {owner.Id}";
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    PolygonData guess = GuessFor(owner, out int quads);
                    if (guess == null || guess.TriangleCount != owner.Polygons.TriangleCount) continue;
                    int authorQuads = AgreeingQuads(owner.Polygons, guess, out int agree);
                    owner.AuthorPolygons = owner.Polygons;
                    owner.AuthorPolygonSource = owner.PolygonSource;
                    owner.AuthorPolygonSourceInfo = owner.PolygonSourceInfo;
                    owner.Polygons = guess;
                    owner.PolygonsGuessed = true;
                    owner.PolygonSource = $"DEBUG: guessed from its triangles, its own polygons set aside: {quads:N0} quads; " +
                        $"{agree:N0} of its {authorQuads:N0} quads guessed right ({(authorQuads == 0 ? 0 : 100.0 * agree / authorQuads):F1} %)";
                    Log?.Line($"Debug guess of '{name}': {quads:N0} quads, {agree:N0} of {authorQuads:N0} author's quads right: {clock.Elapsed.TotalMilliseconds:F0} ms");
                }
                catch (Exception e)
                {
                    Log?.Line($"Debug guess of '{name}' failed ({e.GetType().Name}: {e.Message}); it keeps its own polygons");
                }
            }
        }

        /// <summary>The author's quads (4 corners, 2 triangles), and how many of them the guess made: both triangles in one guessed quad.</summary>
        static int AgreeingQuads(PolygonData author, PolygonData guess, out int agree)
        {
            var first = new Dictionary<int, int>();
            int quads = 0;
            agree = 0;
            for (int t = 0; t < author.TriangleCount; t++)
            {
                int p = author.TrianglePolygon[t];
                if (p < 0 || author.PolygonSize(p) != 4) continue;
                if (!first.TryGetValue(p, out int other)) { first[p] = t; continue; }
                quads++;
                int g = guess.TrianglePolygon[t];
                if (g >= 0 && g == guess.TrianglePolygon[other] && guess.PolygonSize(g) == 4) agree++;
            }
            return quads;
        }

        /// <summary>Meshes whose faces are guessed now.</summary>
        internal int GuessedMeshCount
        {
            get
            {
                int n = 0;
                if (EditSet != null) foreach (MeshEditOwner o in EditSet.Owners) if (o.PolygonsGuessed && o.Polygons != null) n++;
                return n;
            }
        }

        /// <summary>Meshes the user set to triangles in place of a guess.</summary>
        internal int TrianglesChosenCount
        {
            get
            {
                int n = 0;
                if (EditSet != null) foreach (MeshEditOwner o in EditSet.Owners) if (o.UseTriangles) n++;
                return n;
            }
        }

        /// <summary>
        /// The tip's switch: every mesh with guessed faces takes its triangles (<paramref name="useTriangles"/>),
        /// or every mesh set to triangles is guessed again. The faces are rebuilt at once; nothing is
        /// recorded for undo, as nothing in the mesh or the selection's vertices changes.
        /// </summary>
        internal void SetUseTriangles(bool useTriangles)
        {
            if (EditSet == null) return;
            bool changed = false;
            foreach (MeshEditOwner owner in EditSet.Owners)
            {
                if (useTriangles && owner.PolygonsGuessed && owner.AuthorPolygons == null)
                {
                    owner.Polygons = null;
                    owner.PolygonsGuessed = false;
                    owner.UseTriangles = true;
                    owner.PolygonSource = "triangles, as chosen (no polygon record and no FBX to match)";
                    changed = true;
                }
                else if (!useTriangles && owner.UseTriangles)
                {
                    owner.UseTriangles = false;
                    changed = true;
                }
            }
            if (!changed) return;
            if (!useTriangles) GuessMissingPolygons();
            SessionFaces faces = EditSet.BuildFaces();
            Elements?.SetFaces(faces);
            _walks.Clear();
            AfterElementSelectionChanged();
            Log?.Line(useTriangles ? "Guessed faces set aside: triangles" : "Faces guessed again");
            UnityEditor.SceneView.RepaintAll();
        }

        /// <summary>The entry's one-line summary of the faces and what finding the polygons cost (the run log has it too).</summary>
        internal string PolygonSummary { get; private set; }

        /// <summary>Where mesh <paramref name="ownerId"/>'s polygons came from, or why there are none (the window's section header).</summary>
        internal string PolygonSourceOf(int ownerId) =>
            EditSet != null && ownerId >= 0 && ownerId < EditSet.Owners.Count ? EditSet.Owners[ownerId].PolygonSource : null;
    }
}
