using System;

namespace BaviGeometry.MeshEditor
{
    /// <summary>
    /// Holds a script reload while edit mode has unsaved changes (the owner's choice, 2.0.71).
    ///
    /// Why. A reload wipes the session from memory, and <see cref="MeshEditorReloadGuard"/> can only end
    /// it cleanly, so the unsaved changes were lost. Any script change does it: Unity compiles when it
    /// regains focus, and an agent may have saved code while the owner was editing a mesh.
    ///
    /// How. When Unity starts or finishes compiling and a session has unsaved changes, the hold takes
    /// Unity's reload lock (once) and says so. Unity compiles but does not load the new scripts. While
    /// held, it asks twice a second whether the changes are saved or the session has ended; then it lets
    /// go and Unity loads the scripts (and the guard ends edit mode, with nothing left to lose).
    ///
    /// The parts that touch Unity are passed in, so the tests drive it with their own clock and lock.
    /// Not covered: entering Play Mode with domain reload, which does not go through compilation.
    /// </summary>
    internal sealed class ReloadHold
    {
        internal const double PollSeconds = 0.5;

        internal const string HeldMessage =
            "Scripts changed. Edit mode keeps your unsaved changes, so the new scripts wait: they load when you save " +
            "(edit mode then ends) or leave edit mode.";

        readonly Func<bool> _hasUnsavedSession;
        readonly Func<bool> _sessionActive;
        readonly Action _lockReload;
        readonly Action _unlockReload;
        readonly Action<string> _report;
        readonly Func<double> _now;
        double _nextPoll;

        internal ReloadHold(Func<bool> sessionActive, Func<bool> hasUnsavedSession, Action lockReload, Action unlockReload,
                            Action<string> report, Func<double> now)
        {
            _sessionActive = sessionActive;
            _hasUnsavedSession = hasUnsavedSession;
            _lockReload = lockReload;
            _unlockReload = unlockReload;
            _report = report;
            _now = now;
        }

        /// <summary>True while this hold keeps Unity from loading new scripts.</summary>
        internal bool Held { get; private set; }

        /// <summary>Unity started compiling scripts.</summary>
        internal void OnCompilationStarted() => HoldIfUnsaved();

        /// <summary>
        /// Unity finished compiling. Asked again because changes made during the compile (it can take
        /// seconds) would otherwise be lost to the reload that follows.
        /// </summary>
        internal void OnCompilationFinished() => HoldIfUnsaved();

        /// <summary>Every editor update: lets go once the session ends or its changes are saved.</summary>
        internal void Poll()
        {
            if (!Held) return;
            if (!_sessionActive()) { Release(); return; }
            double now = _now();
            if (now < _nextPoll) return;
            _nextPoll = now + PollSeconds;
            if (!_hasUnsavedSession()) Release();
        }

        void HoldIfUnsaved()
        {
            if (Held || !_sessionActive() || !_hasUnsavedSession()) return;
            _lockReload();
            Held = true;
            _nextPoll = _now() + PollSeconds;
            _report(HeldMessage);
        }

        void Release()
        {
            Held = false;
            _unlockReload();
        }
    }
}
