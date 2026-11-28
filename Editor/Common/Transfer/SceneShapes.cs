using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BaviGeometry.Common
{
    /// <summary>
    /// THE SHAPES THE SCENE SHOWS (2.1.0; the owner: "We don't detect shapes that are enabled via 'Shape Changer' Modular Avatar
    /// components. It's hidden from the mesh renderer shape list but it is active"). A Modular Avatar Shape Changer sets a
    /// shape in Modular Avatar's Scene preview and at upload, without touching the renderer's own weight, so the renderer
    /// reads 0 while the Scene shows the shape on. Active shapes from the scene (Docs/43) read the weight here instead:
    ///
    /// | Where the weight comes from | When |
    /// |---|---|
    /// | A Shape Changer that is on (Set, its value) | Modular Avatar is installed and one of its Shape Changers on the avatar sets this shape on this renderer and is on: the last one that is on wins, as Modular Avatar's preview does |
    /// | The renderer's own weight | Everywhere else |
    ///
    /// Whether a Shape Changer is on follows its conditions (its object active, its menu items at their defaults, Inverted),
    /// with one change for a transfer (<see cref="OutfitScope"/>, 2.1.0; the owner: several outfits on one avatar): an outfit
    /// the transfer writes counts as worn, any other outfit as not worn, so NEO Panda's Shape Changer does not reach a transfer
    /// onto AgentKrash, and AgentKrash's own count though it is off in the scene now.
    ///
    /// Modular Avatar is read by reflection, so the package does not depend on it. First its own analysis, the one its Scene
    /// preview shows (<c>ReactiveObjectAnalyzer.Analyze</c>, internal to it, read as 1.18.7 and as 1.19.0 keep it: see
    /// <see cref="ShapeOf"/>); if that cannot be reached, or holds no shape this package can read (another version), the
    /// Shape Changer components themselves (active in the hierarchy, Inverted read, menu items not read). A Delete entry
    /// (Modular Avatar cuts the shape's vertices away at upload) is not a weight and is left out.
    ///
    /// At upload the copy has no Shape Changers left (Modular Avatar runs before the transfer and sets the weights itself), so
    /// this adds nothing there. Read once per avatar and scope until the scene changes (<see cref="ObjectChangeEvents"/>,
    /// Undo) or a second passes.
    /// </summary>
    public static class SceneShapes
    {
        /// <summary>A shape a Shape Changer sets: its value and the Shape Changer that set it.</summary>
        public struct Changed
        {
            public float Value;
            public Component By;
        }

        /// <summary>The weight the scene shows for shape <paramref name="index"/> of <paramref name="renderer"/>: a Shape Changer's, or the renderer's own.</summary>
        public static float Weight(SkinnedMeshRenderer renderer, int index)
        {
            if (renderer == null) return 0f;
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null || index < 0 || index >= mesh.blendShapeCount) return 0f;
            return Weight(renderer, index, ChangedOn(renderer));
        }

        /// <summary>As <see cref="Weight(SkinnedMeshRenderer, int)"/>, with the renderer's <see cref="ChangedOn(SkinnedMeshRenderer)"/> read once by the caller (a loop over its shapes).</summary>
        public static float Weight(SkinnedMeshRenderer renderer, int index, Dictionary<string, float> changed)
        {
            if (changed != null && changed.TryGetValue(renderer.sharedMesh.GetBlendShapeName(index), out float value)) return Mathf.Clamp(value, 0f, 100f);
            return renderer.GetBlendShapeWeight(index);
        }

        /// <summary>The shapes a Shape Changer sets on <paramref name="renderer"/> as the scene has it, by name; null when none.</summary>
        public static Dictionary<string, float> ChangedOn(SkinnedMeshRenderer renderer) => ChangedOn(renderer, null);

        /// <summary>
        /// The shapes a Shape Changer sets on <paramref name="renderer"/> for a transfer of <paramref name="scope"/> (null: as the
        /// scene has it), by name, with their values; null when none. Only shapes the renderer's mesh has.
        /// </summary>
        public static Dictionary<string, float> ChangedOn(SkinnedMeshRenderer renderer, OutfitScope scope)
        {
            Dictionary<string, Changed> all = Detail(renderer, scope);
            if (all == null) return null;
            var values = new Dictionary<string, float>(all.Count);
            foreach (var kv in all) values[kv.Key] = kv.Value.Value;
            return values;
        }

        /// <summary>The Shape Changer that sets <paramref name="shape"/> on <paramref name="renderer"/> for <paramref name="scope"/>, or null (the renderer's own weight).</summary>
        public static Component SetBy(SkinnedMeshRenderer renderer, string shape, OutfitScope scope)
        {
            Dictionary<string, Changed> all = Detail(renderer, scope);
            return all != null && shape != null && all.TryGetValue(shape, out Changed c) ? c.By : null;
        }

        static Dictionary<string, Changed> Detail(SkinnedMeshRenderer renderer, OutfitScope scope)
        {
            if (renderer == null || renderer.sharedMesh == null) return null;
            GameObject root = AvatarRoots.Of(renderer);
            if (root == null) return null;
            Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> all = ForAvatar(root, scope);
            return all != null && all.TryGetValue(renderer, out var own) ? own : null;
        }

        // ── Tests ──

        /// <summary>
        /// Tests only: a stand-in for Modular Avatar (the test projects do not have it). Given the avatar root, the shapes set
        /// on each renderer. Null: Modular Avatar is read.
        /// </summary>
        internal static Func<GameObject, Dictionary<SkinnedMeshRenderer, Dictionary<string, float>>> ForTests;

        // ── The cache ──

        static readonly Dictionary<(GameObject, string), (double At, Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> Shapes)> Cache =
            new Dictionary<(GameObject, string), (double, Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>>)>();
        static bool _hooked;

        /// <summary>Forgets what was read (the scene changed).</summary>
        public static void Forget() => Cache.Clear();

        static Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> ForAvatar(GameObject root, OutfitScope scope)
        {
            if (ForTests != null)
            {
                var stub = ForTests(root);
                if (stub == null) return null;
                var wrapped = new Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>>();
                foreach (var kv in stub)
                {
                    var own = new Dictionary<string, Changed>();
                    foreach (var s in kv.Value) own[s.Key] = new Changed { Value = s.Value };
                    wrapped[kv.Key] = own;
                }
                return wrapped;
            }
            if (!_hooked)
            {
                _hooked = true;
                ObjectChangeEvents.changesPublished += (ref ObjectChangeEventStream _) => Forget();
                Undo.undoRedoPerformed += Forget;
            }
            double now = EditorApplication.timeSinceStartup;
            var key = (root, scope?.Key ?? "");
            if (Cache.TryGetValue(key, out var hit) && now - hit.At < 1.0) return hit.Shapes;
            Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> shapes = null;
            if (ShapeChangerType != null && HasShapeChanger(root))
            {
                shapes = FromAnalyzer(root, scope, out bool unread) ?? FromComponents(root, scope);
                if (unread && shapes != null && !_saidUnread)
                {
                    _saidUnread = true;
                    Debug.Log("[Bavi-Geometry] Modular Avatar's analysis shows none of the shapes its Shape Changers set (a version this package does not read yet); Shape Changers are read from their components (menu items not read).");
                }
            }
            Cache[key] = (now, shapes);
            return shapes;
        }

        static bool _saidUnread;

        static bool HasShapeChanger(GameObject root) => root.GetComponentsInChildren(ShapeChangerType, true).Length > 0;

        static void Add(ref Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> shapes, SkinnedMeshRenderer smr, string name, float value, Component by)
        {
            if (smr == null || smr.sharedMesh == null || string.IsNullOrEmpty(name) || smr.sharedMesh.GetBlendShapeIndex(name) < 0) return;
            shapes ??= new Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>>();
            if (!shapes.TryGetValue(smr, out var own)) shapes[smr] = own = new Dictionary<string, Changed>();
            own[name] = new Changed { Value = value, By = by };
        }

        // ── Modular Avatar, by reflection ──

        const string ShapeChangerName = "nadena.dev.modular_avatar.core.ModularAvatarShapeChanger";
        const string AnalyzerName = "nadena.dev.modular_avatar.core.editor.ReactiveObjectAnalyzer";
        const string BlendshapePrefix = "blendShape.";
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        static Type _shapeChanger, _analyzer;
        static bool _looked;

        static Type ShapeChangerType { get { Look(); return _shapeChanger; } }
        static Type AnalyzerType { get { Look(); return _analyzer; } }

        static void Look()
        {
            if (_looked) return;
            _looked = true;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                _shapeChanger ??= a.GetType(ShapeChangerName, false);
                _analyzer ??= a.GetType(AnalyzerName, false);
            }
        }

        static bool _analyzerFailed;

        static object Get(object o, string name)
        {
            if (o == null) return null;
            Type t = o.GetType();
            return t.GetField(name, All)?.GetValue(o) ?? t.GetProperty(name, All)?.GetValue(o);
        }

        /// <summary>
        /// Tests only: stands in for Modular Avatar's analysis (the Shapes its Analyze returns, for the avatar root). Null:
        /// Modular Avatar's own analysis is run.
        /// </summary>
        internal static Func<GameObject, IDictionary> AnalysisForTests;

        /// <summary>
        /// Modular Avatar's own analysis, as its Scene preview reads it (ShapeChangerPreview: the last rule that is on wins),
        /// with each rule's conditions read through <paramref name="scope"/>. Null when it cannot be reached, and when it holds
        /// no shape this package can read (<paramref name="unread"/>): the caller then reads the components.
        /// </summary>
        static Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> FromAnalyzer(GameObject root, OutfitScope scope, out bool unread)
        {
            unread = false;
            if (_analyzerFailed) return null;
            try
            {
                IDictionary props = AnalysisForTests != null ? AnalysisForTests(root) : Analyze(root);
                if (props == null) return null;

                Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> shapes = null;
                bool read = false;
                foreach (object property in props.Values)
                {
                    if (!(Get(property, "actionGroups") is IList rules)) continue;
                    object active = null;
                    foreach (object rule in rules)
                    {
                        if (rule == null) continue;
                        read |= ShapeOf(property, rule, out _, out _, out _);
                        if (RuleOn(rule, scope)) active = rule;
                    }
                    if (active != null && ShapeOf(property, active, out SkinnedMeshRenderer smr, out string shape, out float value))
                        Add(ref shapes, smr, shape, value, Get(active, "ControllingObject") as Component);
                }
                // The avatar has Shape Changers (the caller checked), so an analysis with no shape this package can read
                // is a Modular Avatar version it does not know yet (1.19.0 was one: U6-1, 2026-11-19).
                if (!read) { unread = true; return null; }
                return shapes ?? new Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>>();
            }
            catch (Exception e)
            {
                // Another Modular Avatar version: read the components instead, and say so once.
                _analyzerFailed = true;
                Debug.Log($"[Bavi-Geometry] Modular Avatar's analysis could not be read ({e.GetBaseException().Message}); Shape Changers are read from their components (menu items not read).");
                return null;
            }
        }

        /// <summary>Runs Modular Avatar's ReactiveObjectAnalyzer on the avatar: its Shapes. Null (and not tried again) when it cannot be reached.</summary>
        static IDictionary Analyze(GameObject root)
        {
            if (AnalyzerType == null) return null;
            ConstructorInfo ctor = null;
            foreach (ConstructorInfo c in AnalyzerType.GetConstructors(All))
            {
                ParameterInfo[] ps = c.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.Name == "ComputeContext") { ctor = c; break; }
            }
            MethodInfo analyze = AnalyzerType.GetMethod("Analyze", All, null, new[] { typeof(GameObject) }, null);
            if (ctor == null || analyze == null) { _analyzerFailed = true; return null; }

            object analyzer = ctor.Invoke(new object[] { null });
            object result = analyze.Invoke(analyzer, new object[] { root });
            if (Get(result, "Shapes") is IDictionary props) return props;
            _analyzerFailed = true;
            return null;
        }

        /// <summary>
        /// The shape one rule of an analyzed property sets: its renderer, name and value. Modular Avatar keeps it in two ways:
        ///
        /// | Modular Avatar | The renderer and shape | The value |
        /// |---|---|---|
        /// | 1.18.7 and before | The property's TargetProp: its TargetObject, and its PropertyName "blendShape." + the name | The rule's Value |
        /// | 1.19.0 and after (its reaction analysis rebuilt, 1.19.0-alpha.0) | The rule's Action, a SetShapeKey: its Renderer and ShapeName | The Action's Value |
        ///
        /// False for any other rule: a Delete entry (1.19: a HideMeshSection, which has no Value), an object toggle, a material.
        /// </summary>
        static bool ShapeOf(object property, object rule, out SkinnedMeshRenderer smr, out string shape, out float value)
        {
            smr = null;
            shape = null;
            value = 0f;
            object key = Get(property, "TargetProp");
            if (key != null)
            {
                smr = Get(key, "TargetObject") as SkinnedMeshRenderer;
                var propName = Get(key, "PropertyName") as string;
                if (propName == null || !propName.StartsWith(BlendshapePrefix, StringComparison.Ordinal)) return false;
                shape = propName.Substring(BlendshapePrefix.Length);
                if (!(Get(rule, "Value") is float v)) return false;
                value = v;
                return smr != null;
            }
            object action = Get(rule, "Action");
            smr = Get(action, "Renderer") as SkinnedMeshRenderer;
            shape = Get(action, "ShapeName") as string;
            if (smr == null || shape == null || !(Get(action, "Value") is float a)) return false;
            value = a;
            return true;
        }

        /// <summary>
        /// A rule is on when every condition holds (none: always), flipped by Inverted, as Modular Avatar's InitiallyActive; a
        /// condition on an object the scope decides (a worn outfit's root and above: on; inside an outfit not worn: off) holds
        /// as the scope says.
        /// </summary>
        static bool RuleOn(object rule, OutfitScope scope)
        {
            if (scope == null) return Get(rule, "InitiallyActive") is bool b && b;
            bool all = true;
            if (Get(rule, "ControllingConditions") is IList conditions)
                foreach (object c in conditions)
                {
                    bool? decided = scope.On(Get(c, "ReferenceObject") as GameObject);
                    bool holds = decided ?? (Get(c, "InitiallyActive") is bool on && on);
                    if (!holds) { all = false; break; }
                }
            bool inverted = Get(rule, "Inverted") is bool inv && inv;
            return all ^ inverted;
        }

        /// <summary>The Shape Changer components themselves: on while active (through <paramref name="scope"/>), flipped by Inverted.</summary>
        static Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> FromComponents(GameObject root, OutfitScope scope)
        {
            Dictionary<SkinnedMeshRenderer, Dictionary<string, Changed>> shapes = null;
            try
            {
                foreach (Component changer in root.GetComponentsInChildren(ShapeChangerType, true))
                {
                    bool inverted = Field(changer, "m_inverted") is bool inv && inv;
                    if (ActiveFor(changer.transform, scope) == inverted) continue;
                    if (!(Field(changer, "m_shapes") is IList list)) continue;
                    foreach (object shape in list)
                    {
                        if (shape == null) continue;
                        Type st = shape.GetType();
                        object change = st.GetField("ChangeType", All)?.GetValue(shape);
                        if (change == null || change.ToString() != "Set") continue;
                        object reference = st.GetField("Object", All)?.GetValue(shape);
                        var go = reference?.GetType().GetMethod("Get", All, null, new[] { typeof(Component) }, null)?.Invoke(reference, new object[] { changer }) as GameObject;
                        var smr = go != null ? go.GetComponent<SkinnedMeshRenderer>() : null;
                        if (st.GetField("Value", All)?.GetValue(shape) is float value)
                            Add(ref shapes, smr, st.GetField("ShapeName", All)?.GetValue(shape) as string, value, changer);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log($"[Bavi-Geometry] Modular Avatar's Shape Changers could not be read ({e.GetBaseException().Message}); the renderers' own weights are used.");
            }
            return shapes;
        }

        /// <summary>Whether an object counts as active: each object up to the avatar active, as the scope decides where it does.</summary>
        static bool ActiveFor(Transform t, OutfitScope scope)
        {
            for (; t != null; t = t.parent)
            {
                bool? decided = scope?.On(t.gameObject);
                if (decided == true) return true;
                if (decided == false) return false;
                if (!t.gameObject.activeSelf) return false;
            }
            return true;
        }

        static object Field(object o, string name)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(o);
            }
            return null;
        }
    }
}
