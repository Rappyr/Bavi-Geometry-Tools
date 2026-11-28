using System;
using System.Collections.Generic;
using UnityEditor;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// UNDO ACROSS TOPOLOGY OPERATIONS (Docs/24, "Undo: the topology stack"). Each operation suspends
    /// the session it replaces instead of disposing it, and keeps it here with its whole history. A
    /// history entry is tied to its set by reference, and a suspended set is the same object, so
    /// nothing is remapped: resuming one is exact.
    ///
    /// | Event | What happens |
    /// |---|---|
    /// | Ctrl+Z with something left in the running session's history | As always |
    /// | Ctrl+Z with that history empty | Resume the session below; the running one goes on the redo side |
    /// | ... and the running session ran shape or group commands since it started | Ask first, naming them: no history step takes those back on their own |
    /// | Ctrl+Y or Ctrl+Shift+Z with nothing left to redo | Resume the session on the redo side |
    /// | Any new action after a resume (an edit, a selection, another operation) | The redo side is disposed (Blender's linear undo) |
    /// | A new operation over the memory budget | The oldest suspended session and its history are dropped, with a status line |
    /// | Any successful write, also a partial batch save | The whole stack is disposed (rule 10): a pre-save session no longer matches the files |
    /// | Exit, by save or Discard All | The whole stack is disposed; Discard leaves every renderer on its origin mesh (rule 12) |
    ///
    /// The budget is memory, not a count (decision D3): a suspended 5×80k session holds about 1 GB
    /// plus its history, a real avatar's about 0.3 GB (Docs/24's spike). It counts each suspended
    /// session's own history.
    /// </summary>
    internal static class MeshEditorTopologyStack
    {
        internal sealed class Entry
        {
            public MeshEditorSession Session;
            /// <summary>The operation between this session and the one above it ("Delete Faces").</summary>
            public string Label;
            public DateTime Time;
            public long Bytes;
        }

        static readonly List<Entry> _undo = new List<Entry>();   // [0] the oldest
        static readonly List<Entry> _redo = new List<Entry>();   // last: the next to redo

        public const string BudgetPref = "BMeshEditor_TopologyUndoBudgetMB";
        public const int DefaultBudgetMB = 2048;

        /// <summary>How much memory the suspended sessions may hold together, histories included. A preference; 2 GB by default.</summary>
        internal static long BudgetBytes => Math.Max(0, (long)EditorPrefs.GetInt(BudgetPref, DefaultBudgetMB)) * 1024L * 1024L;

        internal static int UndoCount => _undo.Count;
        internal static int RedoCount => _redo.Count;
        internal static IReadOnlyList<Entry> UndoEntries => _undo;
        internal static IReadOnlyList<Entry> RedoEntries => _redo;

        /// <summary>
        /// The question before a Ctrl+Z that would also take back commands (decision D4). Test seam;
        /// by default a dialog with Undo and Cancel.
        /// </summary>
        internal static Func<string, string, bool> Confirm = (title, message) =>
            EditorUtility.DisplayDialog(title, message, "Undo", "Cancel");

        static MeshEditorTopologyStack()
        {
            MeshEditorHistoryCoordinator.NewAction += OnNewAction;
        }

        /// <summary>
        /// After an operation: <paramref name="suspended"/> is the session it replaced. Returns what the
        /// budget dropped, in the status line's words, or null.
        /// </summary>
        internal static string Push(MeshEditorSession suspended, string label)
        {
            DisposeRedo();
            var entry = new Entry { Session = suspended, Label = label, Time = DateTime.Now, Bytes = suspended.EstimateBytes() };
            _undo.Add(entry);
            suspended.Log?.Line($"Undo before {label}: the session is kept for Ctrl+Z, about {entry.Bytes / (1024 * 1024)} MB with its history " +
                                $"({_undo.Count} kept, {TotalBytes() / (1024 * 1024)} MB of {BudgetBytes / (1024 * 1024)} MB)");
            return EnforceBudget();
        }

        static long TotalBytes()
        {
            long total = 0;
            foreach (Entry entry in _undo) total += entry.Bytes;
            return total;
        }

        /// <summary>Drop the oldest suspended sessions until the rest fit the budget. Returns the status line's words for them, or null.</summary>
        static string EnforceBudget()
        {
            long budget = BudgetBytes;
            var said = new List<string>();
            while (_undo.Count > 0 && TotalBytes() > budget)
            {
                Entry oldest = _undo[0];
                _undo.RemoveAt(0);
                said.Add($"Undo before {oldest.Label} ({oldest.Time:HH:mm}) is no longer available: the undo memory budget " +
                         $"({budget / (1024 * 1024)} MB) is full.");
                oldest.Session.Log?.Line(said[said.Count - 1] + $" It held about {oldest.Bytes / (1024 * 1024)} MB.");
                oldest.Session.DisposeSuspended();
            }
            return said.Count > 0 ? string.Join(" ", said) : null;
        }

        /// <summary>
        /// Ctrl+Z with the running session's history empty: resume the session below. True when the
        /// key was used (also when the user said Cancel), false when there is nothing below.
        /// </summary>
        internal static bool TryUndoAcross(MeshEditorSession running)
        {
            if (_undo.Count == 0 || running == null) return false;
            Entry below = _undo[_undo.Count - 1];
            string gone = below.Session.MissingRenderer();
            if (gone != null)
            {
                running.ReportStatus($"Undo of {below.Label} cannot run: {gone}.");
                return true;
            }
            string busy = running.SwitchRefusal();
            if (busy != null)
            {
                running.ReportStatus($"Undo of {below.Label} waits: {busy}.");
                return true;
            }
            List<string> also = running.CommandsSinceStart();
            if (also.Count > 0 && !Confirm($"Undo {below.Label}?", $"It also takes back: {string.Join("; ", also)}."))
            {
                running.ReportStatus($"Undo of {below.Label} canceled; nothing changed.");
                return true;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (!Switch(running, below.Session, "Undo of " + below.Label)) return true;
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(new Entry { Session = running, Label = below.Label, Time = DateTime.Now, Bytes = 0 });
            // The time, as the operation's own line has it, so the pause of an undo can be read too
            // (the experience review of 2026-10-10; page 10, section 16 asks the owner for it).
            below.Session.ReportStatus($"Undo {below.Label} · {clock.Elapsed.TotalSeconds:F2} s");
            return true;
        }

        /// <summary>Ctrl+Y with nothing left to redo in the running session: resume the session above.</summary>
        internal static bool TryRedoAcross(MeshEditorSession running)
        {
            if (_redo.Count == 0 || running == null) return false;
            Entry above = _redo[_redo.Count - 1];
            string gone = above.Session.MissingRenderer();
            if (gone != null)
            {
                running.ReportStatus($"Redo of {above.Label} cannot run: {gone}.");
                return true;
            }
            string busy = running.SwitchRefusal();
            if (busy != null)
            {
                running.ReportStatus($"Redo of {above.Label} waits: {busy}.");
                return true;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (!Switch(running, above.Session, "Redo of " + above.Label)) return true;
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(new Entry { Session = running, Label = above.Label, Time = DateTime.Now, Bytes = running.EstimateBytes() });
            string dropped = EnforceBudget();
            above.Session.ReportStatus($"Redo {above.Label} · {clock.Elapsed.TotalSeconds:F2} s" + (dropped != null ? ". " + dropped : ""));
            return true;
        }

        /// <summary>
        /// Make <paramref name="target"/> the running session in place of <paramref name="running"/>.
        /// False when it could not: <paramref name="running"/> is back as it was, with the reason on the
        /// status line and in the Console; or, when even that failed, edit mode ended as Discard All
        /// would (every renderer on its own mesh, every session let go, nothing written), never with
        /// working meshes left on renderers and no session (review of 2026-10-10).
        /// </summary>
        static bool Switch(MeshEditorSession running, MeshEditorSession target, string what)
        {
            try
            {
                running.SuspendForSwitch();
                target.ResumeFromSwitch(running);
                return true;
            }
            catch (Exception e)
            {
                try
                {
                    running.ResumeFromSwitch(null);
                    UnityEngine.Debug.LogError($"[Mesh Editor] {what} failed: the session it goes back to could not be resumed " +
                                               $"({e.GetType().Name}: {e.Message}); nothing changed.\n{e}");
                    running.ReportStatus($"{what} failed: {e.Message}. Nothing changed.");
                }
                catch (Exception again)
                {
                    UnityEngine.Debug.LogError($"[Mesh Editor] {what} failed: the session it goes back to could not be resumed " +
                                               $"({e.GetType().Name}: {e.Message}), and the running session could not be resumed either " +
                                               $"({again.GetType().Name}: {again.Message}). Edit mode ended: each renderer shows its own mesh " +
                                               "again and nothing was written.\n" + again);
                    running.EndAfterFailedSwitch();
                }
                return false;
            }
        }

        /// <summary>True when <paramref name="session"/> is kept on either side of the stack.</summary>
        internal static bool Holds(MeshEditorSession session) =>
            _undo.Exists(e => e.Session == session) || _redo.Exists(e => e.Session == session);

        /// <summary>A new action in the running session (Blender's linear undo): the redo side is gone.</summary>
        static void OnNewAction() => DisposeRedo();

        static void DisposeRedo()
        {
            for (int i = _redo.Count - 1; i >= 0; i--) _redo[i].Session.DisposeSuspended();
            _redo.Clear();
        }

        /// <summary>
        /// Any successful write (rule 10): every suspended session goes. Resuming one after a save would
        /// restore a topology that no longer matches the files.
        /// </summary>
        internal static void DropAfterWrite(MeshEditorSession running)
        {
            // The next save's operations get folders of their own (Docs/36, 2.0.93).
            running?.OperationFoldersThisSave.Clear();
            if (_undo.Count == 0 && _redo.Count == 0) return;
            int count = _undo.Count + _redo.Count;
            DisposeAll();
            running?.Log?.Line($"The save dropped {count} session(s) kept for undo across topology operations: Ctrl+Z no longer crosses them.");
        }

        /// <summary>Every suspended session, on both sides (Exit, a save, and tests).</summary>
        internal static void DisposeAll()
        {
            DisposeRedo();
            for (int i = _undo.Count - 1; i >= 0; i--) _undo[i].Session.DisposeSuspended();
            _undo.Clear();
        }
    }
}
