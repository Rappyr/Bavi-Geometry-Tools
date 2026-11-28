using System;

namespace BaviGeometry.MeshEditor
{
    static class MeshEditorHistoryCoordinator
    {
        static long _nextSerial;
        static int _generation;

        public static int CurrentGeneration => _generation;

        /// <summary>The newest serial handed out, by an action or a history step: an "adjust last" panel holds only while its step's serial is this one.</summary>
        public static long LatestSerial => _nextSerial;

        /// <summary>
        /// Raised by every new action (an edit, a selection change, a topology operation), never by
        /// an undo or redo: the topology stack disposes its redo side then (Docs/24, Blender's linear
        /// undo).
        /// </summary>
        internal static event Action NewAction;

        public static void Reset()
        {
            _nextSerial = 0;
            _generation = 0;
        }

        public static long RecordNewAction()
        {
            unchecked
            {
                _generation++;
                _nextSerial++;
            }
            NewAction?.Invoke();
            return _nextSerial;
        }

        public static long RecordHistoryTraversal()
        {
            unchecked
            {
                _nextSerial++;
                return _nextSerial;
            }
        }
    }
}
