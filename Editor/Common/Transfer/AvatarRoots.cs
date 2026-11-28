using System;
using UnityEngine;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE AVATAR AN OBJECT BELONGS TO (2.0.97): the nearest object above it, or the object itself, that holds VRChat's
    /// avatar descriptor; without one, the topmost object. The upload hands the transfer exactly that avatar, so every
    /// editor path finds it the same way. Until 2.0.97 the component's inspector, its Apply All Groups Now and the
    /// source's "Use the Source's Root" took the topmost object: with avatars under a folder object in the scene,
    /// "All meshes under the avatar" listed, and Apply wrote onto, the meshes of every avatar in that folder, which the
    /// upload never touched.
    ///
    /// The descriptor is found by its type's name, so this compiles without the VRChat SDK.
    /// </summary>
    public static class AvatarRoots
    {
        const string DescriptorTypeName = "VRC.SDK3.Avatars.Components.VRCAvatarDescriptor";

        static Type _descriptor;
        static bool _looked;

        /// <summary>VRChat's avatar descriptor type, or null when the SDK is not in the project.</summary>
        public static Type DescriptorType
        {
            get
            {
                if (_looked) return _descriptor;
                _looked = true;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    _descriptor = assembly.GetType(DescriptorTypeName, false);
                    if (_descriptor != null) break;
                }
                return _descriptor;
            }
        }

        /// <summary>The avatar <paramref name="t"/> belongs to: the nearest descriptor at or above it, else the topmost object.</summary>
        public static GameObject Of(Transform t)
        {
            if (t == null) return null;
            Type descriptor = DescriptorType;
            if (descriptor != null)
            {
                Component found = t.GetComponentInParent(descriptor, true);
                if (found != null) return found.gameObject;
            }
            return t.root.gameObject;
        }

        /// <summary>The avatar a component belongs to (<see cref="Of(Transform)"/>).</summary>
        public static GameObject Of(Component component) => component != null ? Of(component.transform) : null;
    }
}
