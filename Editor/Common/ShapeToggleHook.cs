using System;
using System.Collections.Generic;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE MESH EDITOR'S WAY TO THE ONE-CLICK SHAPE TOGGLE (2.0.97). The owner's usual job: sculpt a shape on the body
    /// in the Mesh Editor, let the Advanced Shape Transfer component carry it onto the outfit at upload, and turn it on
    /// and off with a VRCFury toggle. The setup lives in Shape Transfer (<c>ShapeToggleSetup</c>), which registers itself
    /// here on load; the Mesh Editor calls it through this hook, because the two never reference each other (page 02),
    /// as <see cref="EditSessionLock"/> does the other way round.
    /// </summary>
    public static class ShapeToggleHook
    {
        /// <summary>
        /// Open the Shape Toggle Setup with this body and these shapes ticked (the setup is one click from there). Null
        /// until Shape Transfer has loaded.
        /// </summary>
        public static Action<SkinnedMeshRenderer, IList<string>> OpenSetup;

        /// <summary>True while Shape Transfer has registered <see cref="OpenSetup"/>.</summary>
        public static bool Available => OpenSetup != null;

        /// <summary>True when VRCFury's public API is in the project (the toggle part needs it; the transfer part does not).</summary>
        public static Func<bool> VrcFuryInstalled = () => false;
    }
}
