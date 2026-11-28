using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// Tells tools outside the Mesh Editor which renderer and mesh are currently open in an
    /// edit session, without those tools referencing the Mesh Editor assembly.
    ///
    /// While a session is open the renderer's shared mesh is the session's working mesh: a
    /// display surface whose vertex buffer can hold previews. A transfer that cloned or
    /// repointed it would save preview state as real data and desync the session. So every
    /// tool that writes a renderer's mesh checks <see cref="IsLocked(Renderer)"/> /
    /// <see cref="IsLocked(Mesh)"/> first and refuses with a clear message.
    ///
    /// The Mesh Editor calls <see cref="Acquire"/> on Enter and <see cref="Release"/> on Exit.
    /// </summary>
    public static class EditSessionLock
    {
        static Renderer _renderer;
        static Func<Mesh> _workingMesh;
        static readonly List<(Renderer renderer, Func<Mesh> mesh)> _additional = new List<(Renderer, Func<Mesh>)>();

        /// <summary>True while a Mesh Editor session is open.</summary>
        public static bool IsActive => _renderer != null || _workingMesh != null;

        /// <summary>The renderer that is being edited, or null.</summary>
        public static Renderer ActiveRenderer => _renderer;

        /// <summary>The session's working mesh, or null. Read live because the session can swap it.</summary>
        public static Mesh WorkingMesh => _workingMesh?.Invoke();

        public static void Acquire(Renderer renderer, Func<Mesh> workingMesh)
        {
            _additional.Clear();
            _renderer = renderer;
            _workingMesh = workingMesh;
        }

        /// <summary>Add another owner to the same session's lock without replacing the first.</summary>
        public static void Include(Renderer renderer, Func<Mesh> workingMesh)
        {
            if (renderer == null || workingMesh == null) throw new ArgumentNullException();
            if (!IsActive) { Acquire(renderer, workingMesh); return; }
            if (IsLocked(renderer)) throw new InvalidOperationException("The renderer is already included in the edit lock.");
            _additional.Add((renderer, workingMesh));
        }

        public static void Release()
        {
            _renderer = null;
            _workingMesh = null;
            _additional.Clear();
        }

        public static bool IsLocked(Renderer renderer)
        {
            if (renderer == null) return false;
            if (_renderer == renderer) return true;
            foreach (var owner in _additional) if (owner.renderer == renderer) return true;
            return false;
        }

        public static bool IsLocked(Mesh mesh)
        {
            if (mesh == null) return false;
            if (WorkingMesh == mesh) return true;
            foreach (var owner in _additional) if (owner.mesh() == mesh) return true;
            return false;
        }

        /// <summary>Standard message for a refused operation.</summary>
        public const string RefusalMessage =
            "This mesh is open in the Mesh Editor. Exit edit mode first, then run the operation again.";
    }
}
