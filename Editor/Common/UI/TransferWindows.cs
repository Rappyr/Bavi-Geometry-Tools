using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// The transfer windows that work on the same meshes, Advanced Shape Transfer and Weight Transfer (2.0.97, the owner's
    /// choice: two windows, docked together, not one window with tabs). Each opens as a tab beside the other when that one is
    /// open, and each Meshes card ⋮ opens the other on the same source and avatar. The two assemblies never reference each
    /// other (page 02), so each window registers itself here on load.
    /// </summary>
    public static class TransferWindows
    {
        /// <summary>One registered window: its type, its title, and how to open it on a source and an avatar.</summary>
        public sealed class Entry
        {
            public Type Type;
            public string Title;
            public Action<SkinnedMeshRenderer, GameObject> Open;
        }

        static readonly List<Entry> Entries = new List<Entry>();

        /// <summary>
        /// Registers a window (from its <c>[InitializeOnLoadMethod]</c>). <paramref name="open"/> shows the window and sets
        /// its source and avatar when they are not null.
        /// </summary>
        public static void Register(Type type, string title, Action<SkinnedMeshRenderer, GameObject> open)
        {
            Entries.RemoveAll(e => e.Type == type);
            Entries.Add(new Entry { Type = type, Title = title, Open = open });
        }

        /// <summary>The other registered windows' types: <c>GetWindow</c> docks a new window as a tab beside the first open one.</summary>
        public static Type[] DockBeside(Type self)
        {
            var types = new List<Type>();
            foreach (Entry e in Entries)
                if (e.Type != self) types.Add(e.Type);
            return types.ToArray();
        }

        /// <summary>The other registered windows, for the Meshes card's "Open These Meshes in …" items.</summary>
        public static IEnumerable<Entry> Others(Type self)
        {
            foreach (Entry e in Entries)
                if (e.Type != self) yield return e;
        }
    }
}
