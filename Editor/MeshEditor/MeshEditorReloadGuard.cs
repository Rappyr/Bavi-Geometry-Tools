using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Ends edit mode cleanly before Unity reloads scripts (a code change, or entering Play Mode
    /// with domain reload). A reload wipes the session from memory either way; without this the
    /// renderers were left showing the temporary "(Editing)" meshes, which a scene save would
    /// then keep. Exiting first puts the source or saved meshes back. Since 2.0.71 a reload after
    /// a compile waits while the session has unsaved changes (<see cref="ReloadHold"/>), so this
    /// ends only sessions with nothing to lose, or ones a reload reaches another way (Play Mode).
    /// Also keeps the session's meshes on their renderers when Unity's own Undo or Redo runs
    /// during a session.
    /// </summary>
    [InitializeOnLoad]
    internal static class MeshEditorReloadGuard
    {
        /// <summary>
        /// Keeps new scripts from loading while edit mode has unsaved changes (2.0.71). Unity's lock
        /// is counted; the hold takes it once and gives it back once.
        /// </summary>
        internal static readonly ReloadHold Hold = new ReloadHold(
            sessionActive: () => MeshEditorSession.IsActive,
            hasUnsavedSession: SessionHasUnsavedChanges,
            lockReload: EditorApplication.LockReloadAssemblies,
            unlockReload: () =>
            {
                EditorApplication.UnlockReloadAssemblies();
                Debug.Log("[Mesh Editor] Nothing unsaved in edit mode any more; the changed scripts load now.");
            },
            report: message =>
            {
                Debug.LogWarning("[Mesh Editor] " + message);
                MeshEditorSession.Instance?.ReportStatus(message);
            },
            now: () => Core.EditorClock.Now());

        static MeshEditorReloadGuard()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= EndSessionBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload += EndSessionBeforeReload;
            Undo.undoRedoPerformed -= KeepTheSessionsMeshes;
            Undo.undoRedoPerformed += KeepTheSessionsMeshes;
            CompilationPipeline.compilationStarted -= HoldOnCompilationStarted;
            CompilationPipeline.compilationStarted += HoldOnCompilationStarted;
            CompilationPipeline.compilationFinished -= HoldOnCompilationFinished;
            CompilationPipeline.compilationFinished += HoldOnCompilationFinished;
            EditorApplication.update -= PollHold;
            EditorApplication.update += PollHold;
        }

        static void HoldOnCompilationStarted(object context) => Hold.OnCompilationStarted();
        static void HoldOnCompilationFinished(object context) => Hold.OnCompilationFinished();
        static void PollHold() => Hold.Poll();

        /// <summary>A failed check counts as unsaved: holding a reload is the safe mistake.</summary>
        static bool SessionHasUnsavedChanges()
        {
            try { return MeshEditorSession.Instance != null && MeshEditorSession.Instance.HasUnsavedChanges(); }
            catch { return true; }
        }

        /// <summary>
        /// Unity's Undo or Redo during a session (Ctrl+Z past the start of edit mode reaches it, as do
        /// Edit > Undo and the other windows): a renderer the session edits keeps its working mesh, and
        /// the status line says so (<see cref="Core.MeshEditSet.KeepWorkingMeshesAfterUnityUndo"/>).
        /// </summary>
        internal static void KeepTheSessionsMeshes()
        {
            MeshEditorSession session = MeshEditorSession.Instance;
            if (session?.EditSet == null) return;
            System.Collections.Generic.List<string> kept = session.EditSet.KeepWorkingMeshesAfterUnityUndo();
            if (kept.Count == 0) return;
            session.MarkOverlayDirty();
            session.ReportStatus($"Unity's Undo tried to change the mesh of {string.Join(", ", kept)} while it is open in edit mode; " +
                                 "edit mode kept its own. Leave edit mode (Tab) to undo outside it.");
            Debug.LogWarning($"[Mesh Editor] Unity's Undo or Redo changed the mesh of {string.Join(", ", kept)} during edit mode " +
                             "(a change recorded before edit mode, such as a transfer's). Edit mode put its own mesh back; leave edit mode to undo outside it.");
        }

        internal static void EndSessionBeforeReload()
        {
            if (!MeshEditorSession.IsActive) return;
            bool unsaved = false;
            try { unsaved = MeshEditorSession.Instance.HasUnsavedChanges(); }
            catch { unsaved = true; }
            Debug.LogWarning("[Mesh Editor] Scripts are reloading, so edit mode ended" +
                (unsaved ? " and its unsaved changes were lost" : string.Empty) +
                ". Each renderer shows its own mesh again.");
            MeshEditorSession.Exit();
        }
    }
}
