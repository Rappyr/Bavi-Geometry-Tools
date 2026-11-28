using System;
using UnityEditor;
using UnityEngine;

namespace BaviGeometry.ShapeTransfer
{
    /// <summary>
    /// VRCFURY TOGGLES THROUGH ITS PUBLIC API, BY REFLECTION (2.0.97). The release compiles and runs without VRCFury; when
    /// VRCFury is installed, <c>com.vrcfury.api.FuryComponents.CreateToggle</c> makes a toggle and
    /// <c>FuryActionSet.AddBlendshape(name, 100)</c> gives it a blendshape action on every renderer (VRCFury's own
    /// default), so one toggle turns the shape on the body and on every outfit mesh the transfer gave it.
    ///
    /// | Step | Order at upload |
    /// |---|---|
    /// | Advanced Shape Transfer writes the shape onto the outfit meshes | −10500 |
    /// | VRCFury builds the toggle; its blendshape action finds every mesh that has the shape by then | −10000 |
    ///
    /// Checked against VRCFury 1.1426.0 (its <c>PublicApi</c> folder and <c>BlendShapeAction.allRenderers = true</c>).
    /// </summary>
    internal static class VrcFuryToggles
    {
        const string ApiTypeName = "com.vrcfury.api.FuryComponents";
        const string ComponentTypeName = "VF.Model.VRCFury";

        static Type _api, _component;
        static bool _looked;

        static void Look()
        {
            if (_looked) return;
            _looked = true;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                _api ??= assembly.GetType(ApiTypeName, false);
                _component ??= assembly.GetType(ComponentTypeName, false);
            }
        }

        /// <summary>True when VRCFury's public API and its component are in the project.</summary>
        public static bool Available
        {
            get
            {
                Look();
                return _api != null && _component != null;
            }
        }

        /// <summary>
        /// Add a VRCFury toggle to <paramref name="host"/>: <paramref name="menuPath"/> in the avatar's menu, the
        /// blendshape <paramref name="shape"/> at 100 on every renderer while on. Returns the component it added.
        /// </summary>
        public static Component Make(GameObject host, string menuPath, string shape, bool saved = false, bool defaultOn = false, bool slider = false) =>
            Make(host, menuPath, new[] { shape }, saved, defaultOn, slider);

        /// <summary>One toggle that sets every one of <paramref name="shapes"/> to 100 on every renderer (2.0.100: a named toggle for several shapes).</summary>
        public static Component Make(GameObject host, string menuPath, System.Collections.Generic.IList<string> shapes, bool saved = false, bool defaultOn = false, bool slider = false)
        {
            if (!Available || host == null) return null;
            var before = host.GetComponents(_component);
            object toggle = _api.GetMethod("CreateToggle").Invoke(null, new object[] { host });
            Type t = toggle.GetType();
            t.GetMethod("SetMenuPath").Invoke(toggle, new object[] { menuPath });
            if (saved) t.GetMethod("SetSaved").Invoke(toggle, null);
            if (defaultOn) t.GetMethod("SetDefaultOn").Invoke(toggle, null);
            if (slider) t.GetMethod("SetSlider").Invoke(toggle, new object[] { true });
            object actions = toggle.GetType().GetMethod("GetActions").Invoke(toggle, null);
            System.Reflection.MethodInfo add = actions.GetType().GetMethod("AddBlendshape");
            foreach (string shape in shapes) add.Invoke(actions, new object[] { shape, 100f, null });
            foreach (Component c in host.GetComponents(_component))
                if (Array.IndexOf(before, c) < 0)
                {
                    EditorUtility.SetDirty(c);
                    return c;
                }
            return null;
        }

        /// <summary>Every blendshape a VRCFury toggle under <paramref name="root"/> sets (for the setup's "has toggle" notes).</summary>
        public static System.Collections.Generic.HashSet<string> ShapesWithToggles(GameObject root)
        {
            var shapes = new System.Collections.Generic.HashSet<string>();
            if (!Available || root == null) return shapes;
            foreach (Component c in root.GetComponentsInChildren(_component, true))
                foreach (string shape in ShapesOf(c)) shapes.Add(shape);
            return shapes;
        }

        /// <summary>The blendshapes a VRCFury toggle sets; none when the component is not a toggle.</summary>
        static System.Collections.Generic.IEnumerable<string> ShapesOf(Component vrcFury)
        {
            var so = new SerializedObject(vrcFury);
            SerializedProperty content = so.FindProperty("content");
            if (content == null || content.propertyType != SerializedPropertyType.ManagedReference) yield break;
            if (!content.managedReferenceFullTypename.EndsWith("VF.Model.Feature.Toggle", StringComparison.Ordinal)) yield break;
            SerializedProperty actions = content.FindPropertyRelative("state.actions");
            if (actions == null || !actions.isArray) yield break;
            for (int i = 0; i < actions.arraySize; i++)
            {
                SerializedProperty action = actions.GetArrayElementAtIndex(i);
                if (action.propertyType != SerializedPropertyType.ManagedReference) continue;
                if (!action.managedReferenceFullTypename.EndsWith("BlendShapeAction", StringComparison.Ordinal)) continue;
                SerializedProperty name = action.FindPropertyRelative("blendShape");
                if (name != null && !string.IsNullOrEmpty(name.stringValue)) yield return name.stringValue;
            }
        }

        /// <summary>The VRCFury toggle under <paramref name="root"/> that sets the blendshape <paramref name="shape"/>, or null.</summary>
        public static Component Find(GameObject root, string shape)
        {
            if (!Available || root == null) return null;
            foreach (Component c in root.GetComponentsInChildren(_component, true))
                if (SetsShape(c, shape)) return c;
            return null;
        }

        /// <summary>
        /// Whether a VRCFury component is a toggle whose state sets <paramref name="shape"/>. Read through its serialized
        /// data (<c>content</c>, a Toggle; <c>content.state.actions</c>, each a BlendShapeAction with <c>blendShape</c>),
        /// so no VRCFury type is needed at compile time.
        /// </summary>
        internal static bool SetsShape(Component vrcFury, string shape)
        {
            foreach (string s in ShapesOf(vrcFury))
                if (s == shape) return true;
            return false;
        }
    }
}
